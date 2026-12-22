using System.Collections.Generic;
using UnityEngine;

namespace QOL_Realisim_Fixes
{
    // "How snowy is the ground here?" (0 = bare, 1 = full snow), read from
    // the same data the terrain shader uses.
    //
    // Every terrain tile's material (Shader Graphs/TerrainShader2) carries a
    // greyscale _snowmask texture plus _snow_level / _snow_patchiness. The
    // shader's actual formula isn't recoverable (the exported shader is a
    // property stub), but the masks are bright on peaks and black on water,
    // so snow is where the mask is ABOVE the level; patchiness is used as
    // the soft band either side. Verbose logging prints the raw mask value
    // and level so the threshold can be checked against what's on screen.
    //
    // UV mapping, verified from the tile meshes' own vertex data (Inland
    // x1y1 and Terrain1 quadrant1, exact to 4 decimals):
    //   u = 0.5 - localX / sizeX,  v = 0.5 - localZ / sizeZ
    // (local = relative to the mesh bounds centre). The naval map's island
    // meshes use a different UV layout, so only big tiled terrain meshes
    // (>= 20 km a side) are trusted; anything else reads as no snow.
    //
    // The masks aren't CPU-readable, so each tile's mask is copied once
    // through the GPU (Blit + ReadPixels) into a small byte grid the first
    // time anything asks about that tile.
    internal static class SnowSurface
    {
        private const int GridSize = 512;
        private const float MinTileSizeMeters = 20000f;
        private const float MinBand = 0.05f;
        private const float ProbeHeight = 30f;
        private const float ProbeDistance = 120f;

        private sealed class Tile
        {
            public bool Valid;
            public Transform Transform;
            public Bounds MeshBounds;
            public byte[] Mask;
            public float Level;
            public float Band;
        }

        private static readonly Dictionary<int, Tile> _tiles = new Dictionary<int, Tile>();

        internal struct Sample
        {
            public float Snow;
            public float Mask;
            public float Level;
            public bool OnTile;
        }

        // Snow under a world position: raycasts straight down for the
        // terrain collider first.
        internal static Sample SampleBelow(Vector3 worldPosition)
        {
            Vector3 origin = worldPosition + Vector3.up * ProbeHeight;
            if (Physics.Raycast(origin, Vector3.down, out RaycastHit hit, ProbeDistance, PhysicsLayers.StaticsMask))
            {
                return SampleAt(hit.collider, hit.point);
            }
            return default;
        }

        internal static Sample SampleAt(Collider collider, Vector3 worldPoint)
        {
            if (collider == null)
            {
                return default;
            }
            Tile tile = GetTile(collider);
            if (tile == null || !tile.Valid || tile.Transform == null)
            {
                return default;
            }

            Vector3 local = tile.Transform.InverseTransformPoint(worldPoint);
            float u = 0.5f - (local.x - tile.MeshBounds.center.x) / tile.MeshBounds.size.x;
            float v = 0.5f - (local.z - tile.MeshBounds.center.z) / tile.MeshBounds.size.z;
            float mask = SampleBilinear(tile.Mask, u, v);
            float snow = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(tile.Level - tile.Band, tile.Level + tile.Band, mask));
            return new Sample { Snow = snow, Mask = mask, Level = tile.Level, OnTile = true };
        }

        private static Tile GetTile(Collider collider)
        {
            int id = collider.GetInstanceID();
            if (_tiles.TryGetValue(id, out Tile tile))
            {
                // Scene reloads recycle instance IDs only for new objects;
                // a destroyed tile's transform reads as null.
                if (tile.Transform != null || !tile.Valid)
                {
                    return tile;
                }
                _tiles.Remove(id);
            }
            tile = BuildTile(collider);
            _tiles[id] = tile;
            return tile;
        }

        private static Tile BuildTile(Collider collider)
        {
            Tile tile = new Tile();
            MeshRenderer renderer = collider.GetComponent<MeshRenderer>();
            MeshFilter filter = collider.GetComponent<MeshFilter>();
            if (renderer == null || filter == null || filter.sharedMesh == null)
            {
                return tile;
            }
            Material material = renderer.sharedMaterial;
            if (material == null || !material.HasProperty("_snowmask") || !material.HasProperty("_snow_level"))
            {
                return tile;
            }
            Bounds bounds = filter.sharedMesh.bounds;
            if (bounds.size.x < MinTileSizeMeters || bounds.size.z < MinTileSizeMeters)
            {
                return tile;
            }
            Texture mask = material.GetTexture("_snowmask");
            if (mask == null)
            {
                return tile;
            }

            tile.Mask = ReadMask(mask);
            if (tile.Mask == null)
            {
                return tile;
            }
            tile.Transform = collider.transform;
            tile.MeshBounds = bounds;
            tile.Level = material.GetFloat("_snow_level");
            tile.Band = Mathf.Max(MinBand, material.HasProperty("_snow_patchiness") ? material.GetFloat("_snow_patchiness") : 0f);
            tile.Valid = true;

            if (VerboseLoggingConfig.Enabled.Value)
            {
                SoundPropagation.Log.LogInfo(
                    $"[SnowDiag] Read snow mask for tile '{collider.name}' ({mask.name}, {mask.width}x{mask.height}) "
                    + $"level={tile.Level:F2} band={tile.Band:F2} size={bounds.size.x:F0}x{bounds.size.z:F0}m");
            }
            return tile;
        }

        // GPU copy into a linear RGBA32 render target, then back to the CPU.
        // Linear target = the same value the terrain shader samples.
        private static byte[] ReadMask(Texture source)
        {
            RenderTexture previous = RenderTexture.active;
            RenderTexture target = RenderTexture.GetTemporary(
                GridSize, GridSize, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            Texture2D cpu = null;
            try
            {
                Graphics.Blit(source, target);
                RenderTexture.active = target;
                cpu = new Texture2D(GridSize, GridSize, TextureFormat.RGBA32, false, true);
                cpu.ReadPixels(new Rect(0, 0, GridSize, GridSize), 0, 0, false);
                Color32[] pixels = cpu.GetPixels32();
                byte[] mask = new byte[pixels.Length];
                for (int i = 0; i < pixels.Length; i++)
                {
                    mask[i] = pixels[i].r;
                }
                return mask;
            }
            catch (System.Exception ex)
            {
                SoundPropagation.Log.LogWarning($"[SnowDiag] Could not read snow mask '{source.name}': {ex.Message}");
                return null;
            }
            finally
            {
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(target);
                if (cpu != null)
                {
                    Object.Destroy(cpu);
                }
            }
        }

        private static float SampleBilinear(byte[] grid, float u, float v)
        {
            float x = Mathf.Clamp(u * GridSize - 0.5f, 0f, GridSize - 1.001f);
            float y = Mathf.Clamp(v * GridSize - 0.5f, 0f, GridSize - 1.001f);
            int x0 = (int)x;
            int y0 = (int)y;
            float fx = x - x0;
            float fy = y - y0;
            int row0 = y0 * GridSize;
            int row1 = row0 + GridSize;
            float a = Mathf.Lerp(grid[row0 + x0], grid[row0 + x0 + 1], fx);
            float b = Mathf.Lerp(grid[row1 + x0], grid[row1 + x0 + 1], fx);
            return Mathf.Lerp(a, b, fy) / 255f;
        }
    }
}

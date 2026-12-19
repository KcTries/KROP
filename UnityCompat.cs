using System.Reflection;
using UnityEngine;

namespace QOL_Realisim_Fixes
{
    // Unity 6 (Nuclear Option 0.35+) added ReadOnlySpan<T> overloads next to
    // the old array ones on a few APIs. This project targets net472, whose
    // reference assemblies have no Span types, so the C# compiler can't even
    // resolve the method group (CS0518) -- calling the plain array overload
    // directly doesn't compile anymore. Binding the array overload by exact
    // signature through reflection sidesteps overload resolution entirely,
    // and the call itself still runs the game's real array overload.
    // (Gradient.SetKeys has the same problem but its colorKeys/alphaKeys
    // property setters do the same job, so those call sites just use them.)
    internal static class UnityCompat
    {
        private static readonly MethodInfo AudioClipSetDataArray =
            typeof(AudioClip).GetMethod("SetData", new[] { typeof(float[]), typeof(int) });

        private static readonly MethodInfo LoadImageArray =
            typeof(ImageConversion).GetMethod("LoadImage", new[] { typeof(Texture2D), typeof(byte[]) });

        internal static bool SetData(AudioClip clip, float[] data, int offsetSamples)
        {
            return (bool)AudioClipSetDataArray.Invoke(clip, new object[] { data, offsetSamples });
        }

        internal static bool LoadImage(Texture2D texture, byte[] data)
        {
            return (bool)LoadImageArray.Invoke(null, new object[] { texture, data });
        }
    }
}

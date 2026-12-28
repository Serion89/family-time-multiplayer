extern alias engine;
using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using RealAnimator = engine::UnityEngine.Animator;

namespace UnityEngine
{
    // Stripped from the game's managed code, but still in the engine. See Background.cs for why it has this name.
    internal static class Animator
    {
        [MethodImpl((short)0x1000)]
        internal static extern void set_cullingMode_Injected(IntPtr animator, int mode);
    }
}

namespace FamilyTimeMP
{
    /// <summary>Unity stops animating what no camera here sees, also when it matters on another machine.</summary>
    internal static class Unseen
    {
        private const int AlwaysAnimate = 0;
        private static readonly FieldInfo Native = typeof(engine::UnityEngine.Object).GetField("m_CachedPtr", BindingFlags.Instance | BindingFlags.NonPublic);
        private static bool _failed;

        public static void KeepAnimating(RealAnimator animator)
        {
            if (_failed || animator == null) return;
            try
            {
                IntPtr pointer = Native == null ? IntPtr.Zero : (IntPtr)Native.GetValue(animator);
                if (pointer == IntPtr.Zero) throw new InvalidOperationException("no native object");
                UnityEngine.Animator.set_cullingMode_Injected(pointer, AlwaysAnimate);
            }
            catch (Exception ex)
            {
                _failed = true;
                Log.Warn("Wolf Mama only moves while her player looks at her: " + ex.Message);
            }
        }
    }
}

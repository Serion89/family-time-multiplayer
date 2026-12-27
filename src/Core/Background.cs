extern alias engine;
using System;
using System.Runtime.CompilerServices;
using RealApplication = engine::UnityEngine.Application;

namespace System.Runtime.CompilerServices
{
    // Its constructors were stripped, too. The compiler only looks at the name.
    internal sealed class MethodImplAttribute : Attribute
    {
        public MethodImplAttribute(short options) { }
    }
}

namespace UnityEngine
{
    // The setter of Application.runInBackground was stripped from the game's managed code, but the engine still
    // has it. Mono finds native methods by the full type name, so this declaration has to be called
    // UnityEngine.Application. Everything else uses the real class through the "engine" alias.
    internal static class Application
    {
        [MethodImpl((short)0x1000)]
        internal static extern void set_runInBackground(bool value);
    }
}

namespace FamilyTimeMP
{
    internal static class Background
    {
        private static bool _failed;

        public static string DataPath { get { return RealApplication.dataPath; } }

        /// <summary>Without this, a host who switches to another window stops the world for everyone.</summary>
        public static void KeepRunning(bool value)
        {
            if (_failed || RealApplication.runInBackground == value) return;
            try
            {
                UnityEngine.Application.set_runInBackground(value);
                if (RealApplication.runInBackground != value) throw new InvalidOperationException("the engine ignored it");
            }
            catch (Exception ex)
            {
                _failed = true;
                Log.Warn("The game will pause while its window is not in front: " + ex.Message);
            }
        }
    }
}

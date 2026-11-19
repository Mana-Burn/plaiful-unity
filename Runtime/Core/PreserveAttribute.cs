using System;

namespace PlaifulSdk
{
    /// <summary>
    /// Keeps a member from being removed by Unity's managed code stripping (the linker honours any attribute named
    /// <c>PreserveAttribute</c>). Used on types that are only reached through JSON reflection.
    /// </summary>
    [AttributeUsage(AttributeTargets.All, Inherited = false)]
    internal sealed class PreserveAttribute : Attribute
    {
    }
}

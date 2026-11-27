using System;
using System.Collections.Generic;

namespace LivingWorld.Testing
{
    /// <summary>Compat wave D (specs/compat-wave-d.md): the seam between the wave C plan and the two parts' case files. A part without an implementing partial adds nothing.</summary>
    public static partial class CompatChecks
    {
        static partial void WaveDGroupsE1(Action<string, bool, string> group);
        static partial void WaveDCasesE1(List<(string group, string name, Func<string> body)> cases);
        static partial void WaveDSkipE1(string name, string skip, ref bool allowed);
        static partial void WaveDGroupsE2(Action<string, bool, string> group);
        static partial void WaveDCasesE2(List<(string group, string name, Func<string> body)> cases);
        static partial void WaveDSkipE2(string name, string skip, ref bool allowed);
    }
}

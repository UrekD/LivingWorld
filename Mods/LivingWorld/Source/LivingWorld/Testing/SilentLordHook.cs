namespace LivingWorld.Testing
{
    /// <summary>Test-only switch (LIVINGWORLD_SILENT_LORD_HOOK=1): makes the RemoveLord postfix return at once, simulating the game's hook staying silent.</summary>
    internal static class SilentLordHook
    {
        internal static readonly bool Enabled = System.Environment.GetEnvironmentVariable("LIVINGWORLD_SILENT_LORD_HOOK") == "1";
    }
}
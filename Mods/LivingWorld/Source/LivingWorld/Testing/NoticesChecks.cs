namespace LivingWorld.Testing
{
    internal static partial class NoticesChecks
    {
        internal static void Register()
        {
            if (AutoTest.Plan != "notices") return;
            RegisterTerms();
            RegisterMatters();
            RegisterMerchantEta();
            RegisterFairs();
            RegisterDigest();
            RegisterArrivalOrigin();
            RegisterBandWords();
        }

        static partial void RegisterTerms();
        static partial void RegisterMatters();
        static partial void RegisterMerchantEta();
        static partial void RegisterFairs();
        static partial void RegisterDigest();
        static partial void RegisterArrivalOrigin();
        static partial void RegisterBandWords();
    }
}

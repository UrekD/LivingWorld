using System;
using UnityEngine;
using Verse;

namespace LivingWorld.Testing
{
    internal static class PartyIconChecks
    {
        // Keep the oracle independent of the party, its kind def and the mission texture fields.
        internal static Texture2D Expected(string path)
        {
            Texture2D texture = ContentFinder<Texture2D>.Get(path);
            if (texture == null || texture == BaseContent.BadTex)
                throw new InvalidOperationException($"Missing party texture at {path}");
            return texture;
        }

        internal static bool Matches(WorldParty party, Texture2D expected) =>
            party.Material.mainTexture == expected && party.ExpandingIcon == expected;
    }
}

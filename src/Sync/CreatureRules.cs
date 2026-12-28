namespace FamilyTimeMP
{
    /// <summary>The decisions of <see cref="CreatureSync"/> that need no running game.</summary>
    internal static class CreatureRules
    {
        public const ushort NoId = 65535;
        public const float ClaimSeconds = 1.5f;
        public const float RefreshSeconds = 0.9f;  // claimed creatures; must stay under ClaimSeconds
        public const float RestingSeconds = 6f;    // everything else that did not move

        /// <summary>
        /// Whether a kill that a guest's own game made counts. The host leads every fight that no player is part
        /// of. A guest's game counts only what goes into a cauldron, and what its own pups or hands are at.
        /// </summary>
        public static bool KillIsReal(bool victimIsPup, bool victimLed, bool ownPupNear, bool atCauldron)
        {
            if (atCauldron) return true;
            if (victimIsPup) return false; // pups do not hunt pups, so an enemy did it
            return victimLed || ownPupNear;
        }

        /// <summary>
        /// Host: whether a guest may say where a pup is. Its owner may, and whoever holds it, up to the moment of
        /// putting it down. While somebody holds it, nobody else may.
        /// </summary>
        public static bool MayLeadPup(bool owner, bool carries, bool carriedBefore, bool otherCarries)
        {
            return !otherCarries && (owner || carries || carriedBefore);
        }

        /// <summary>Whether a pup is held by a player it does not belong to. 0 means that nobody holds it.</summary>
        public static bool SaysUncle(int holder, int owner) { return holder != 0 && holder != owner; }

        /// <summary>A network id that is free, the wanted one if possible.</summary>
        public static ushort FreeId(ushort wanted, System.Predicate<ushort> taken)
        {
            ushort id = wanted;
            for (int i = 0; i < 65536; i++, id++)
            {
                if (id != NoId && !taken(id)) return id;
            }
            return NoId;
        }

        /// <summary>
        /// The game creates and deletes creatures one update after it was asked to. The number of the action is the
        /// one of the frame before, when that frame had one. Returns 0 to mean "take the number of this frame".
        /// </summary>
        public static int ActionBehind(int now, int numberedFrame, int earlierFrame, int number)
        {
            if (numberedFrame == now - 1) return number;
            if (numberedFrame == now && earlierFrame == now - 1) return number - 1;
            return 0;
        }

        /// <summary>How long an unchanged creature may go without being sent again.</summary>
        public static float Repeat(bool claimed) { return claimed ? RefreshSeconds : RestingSeconds; }
    }
}

using System;

namespace FamilyTimeMP
{
    /// <summary>The contents of one cauldron as plain numbers.</summary>
    internal struct Pot
    {
        public byte Recipe;       // the game's recipe number, 0 = none
        public bool Water, Wood;
        public int Servings;
        public int[] Counts;      // one per ingredient of the recipe

        public int Count(int i) { return Counts != null && i < Counts.Length ? Counts[i] : 0; }

        public bool Same(Pot other)
        {
            if (Recipe != other.Recipe || Water != other.Water || Wood != other.Wood || Servings != other.Servings) return false;
            int length = Math.Max(Counts == null ? 0 : Counts.Length, other.Counts == null ? 0 : other.Counts.Length);
            for (int i = 0; i < length; i++) if (Count(i) != other.Count(i)) return false;
            return true;
        }
    }

    /// <summary>Puts a guest's change into the host's cauldron, so that two players who add at once both count.</summary>
    internal static class StationMath
    {
        /// <summary>How many portions the guest took out of a cauldron.</summary>
        public static int Taken(Pot before, Pot after)
        {
            // An emptied cauldron may have no recipe any more.
            if (after.Recipe != before.Recipe && after.Recipe != 0) return 0;
            return Math.Max(0, before.Servings - (after.Recipe == 0 ? 0 : after.Servings));
        }

        /// <summary>How many of the portions a guest took were not there any more, because someone else was faster.</summary>
        public static int Missing(Pot host, Pot before, Pot after)
        {
            return Math.Max(0, Taken(before, after) - (host.Recipe == before.Recipe ? host.Servings : 0));
        }

        /// <summary>The recipe the merged cauldron has. It decides which limits apply.</summary>
        public static byte Recipe(Pot host, Pot before, Pot after) { return after.Recipe != before.Recipe ? after.Recipe : host.Recipe; }

        /// <summary>
        /// <paramref name="additive"/> is true for something the guest did by hand: the difference is added. Otherwise
        /// the change came from the guest's own simulation, which the host's runs too: then more means "at least" and
        /// less means "at most", so nothing counts twice. <paramref name="need"/> and <paramref name="maxServings"/>
        /// belong to the recipe of the result.
        /// </summary>
        public static Pot Merge(Pot host, Pot before, Pot after, bool additive, int[] need, int maxServings)
        {
            byte recipe = Recipe(host, before, after);
            bool switched = recipe != host.Recipe;
            Pot result = new Pot
            {
                Recipe = recipe,
                Water = after.Water != before.Water ? after.Water : host.Water,
                Wood = after.Wood != before.Wood ? after.Wood : host.Wood,
                Servings = switched ? 0 : host.Servings,
                Counts = new int[need.Length]
            };
            bool counted = false;
            for (int i = 0; i < need.Length; i++)
            {
                int have = switched ? 0 : host.Count(i);
                // A guest's numbers for another recipe mean nothing here.
                if (after.Recipe == recipe)
                {
                    int from = before.Recipe == recipe ? before.Count(i) : 0, to = after.Count(i);
                    int next = additive ? have + (to - from) : to > from ? Math.Max(have, to) : to < from ? Math.Min(have, to) : have;
                    next = Math.Max(0, Math.Min(need[i], next));
                    counted |= next != have;
                    have = next;
                }
                result.Counts[i] = Math.Max(0, Math.Min(need[i], have));
            }
            if (after.Recipe == recipe && before.Recipe == recipe && after.Servings != before.Servings)
                result.Servings = additive ? result.Servings + (after.Servings - before.Servings)
                    : after.Servings > before.Servings ? Math.Max(result.Servings, after.Servings) : Math.Min(result.Servings, after.Servings);
            result.Servings = Math.Max(0, Math.Min(maxServings, result.Servings));

            bool complete = need.Length > 0;
            for (int i = 0; i < need.Length; i++) complete &= result.Counts[i] >= need[i];
            if (maxServings > 0 && !switched && host.Servings > 0 && result.Servings == 0)
            {
                // The last portion was taken: the cauldron is empty again.
                result.Water = result.Wood = false;
                for (int i = 0; i < result.Counts.Length; i++) result.Counts[i] = 0;
            }
            else if (complete && counted && result.Servings == 0) result.Servings = maxServings; // the two halves met here
            if (result.Servings > 0 && !(result.Water && complete)) result.Servings = 0;
            return result;
        }
    }
}

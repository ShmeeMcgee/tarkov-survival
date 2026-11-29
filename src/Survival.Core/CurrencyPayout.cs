using System;
using System.Collections.Generic;
using System.Linq;

namespace TarkovSurvival
{
    // Selling at a camp (user, Nov 25: "if you already have roubles, make the payout stack"): the payout first tops up the
    // money stacks the player already carries - fullest first, as Tarkov's own trader screen does - and only the remainder
    // becomes new stacks of at most the native maximum.
    public static class CurrencyPayout
    {
        public sealed class Plan
        {
            public List<(int Stack, int Amount)> TopUps = new List<(int Stack, int Amount)>();
            public List<int> NewStacks = new List<int>();
        }

        // counts: the current size of each carried stack of this currency; index order is kept in TopUps.
        public static Plan Make(long total, IReadOnlyList<int> counts, int maxStack)
        {
            if (total < 0 || maxStack <= 0 || counts == null) throw new ArgumentException("A payout needs a positive maximum and the carried stacks.");
            var plan = new Plan();
            long left = total;
            foreach (int index in Enumerable.Range(0, counts.Count).Where(i => counts[i] > 0 && counts[i] < maxStack).OrderByDescending(i => counts[i]).ThenBy(i => i))
            {
                if (left == 0) break;
                int amount = (int)Math.Min(left, maxStack - counts[index]);
                plan.TopUps.Add((index, amount));
                left -= amount;
            }
            while (left > 0)
            {
                int amount = (int)Math.Min(left, maxStack);
                plan.NewStacks.Add(amount);
                left -= amount;
            }
            return plan;
        }
    }
}

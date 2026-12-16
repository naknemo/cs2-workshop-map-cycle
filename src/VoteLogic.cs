// The parts of the map vote that don't need the game, so they can be tested without a server (test/MapVote).
namespace WorkshopMapCycle;

public static class VoteLogic
{
    /// <summary>Rounds until the match is over for certain, or null without a round limit.
    /// With clinch on, the match ends as soon as one team can't be caught any more.</summary>
    public static int? RoundsLeft(int maxRounds, int played, int bestScore, bool clinch)
    {
        if (maxRounds <= 0) return null;
        var left = maxRounds - played;
        if (clinch) left = Math.Min(left, maxRounds / 2 + 1 - bestScore);
        return Math.Max(0, left);
    }

    /// <summary>Is it time for the vote about the next map?</summary>
    public static bool EndVoteDue(int? roundsLeft, double? secondsLeft, int atRounds, double atMinutes) =>
        (roundsLeft is { } r && r <= atRounds) || (secondsLeft is { } s && s <= atMinutes * 60);

    /// <summary>Picks n different items. An item with weight 2 is twice as likely as one with weight 1, and weight 0 is never picked.</summary>
    public static List<T> Pick<T>(IEnumerable<T> from, Func<T, double> weight, int n, Random rnd)
    {
        var pool = from.Where(x => weight(x) > 0).ToList();
        var picked = new List<T>();
        while (picked.Count < n && pool.Count > 0)
        {
            var roll = rnd.NextDouble() * pool.Sum(weight);
            var i = 0;
            while (i < pool.Count - 1 && (roll -= weight(pool[i])) >= 0) i++;
            picked.Add(pool[i]);
            pool.RemoveAt(i);
        }
        return picked;
    }

    /// <summary>The option with the most votes, a random one of them when it is a tie. Null when nobody voted.</summary>
    public static (string Option, int Votes)? Winner(IEnumerable<string> votes, Random rnd)
    {
        var g = votes.GroupBy(v => v).OrderByDescending(x => x.Count()).ToList();
        if (g.Count == 0) return null;
        var best = g.TakeWhile(x => x.Count() == g[0].Count()).ToList();
        return (best[rnd.Next(best.Count)].Key, g[0].Count());
    }

    public static string Time(double seconds)
    {
        var s = (int)Math.Max(0, seconds);
        return $"{s / 60}:{s % 60:00}";
    }
}

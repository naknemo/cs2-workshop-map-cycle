using WorkshopMapCycle;
int n = 0;
void Is(object? got, object? want) { n++; if (!Equals(got, want)) { Console.WriteLine($"check {n}: got {got ?? "null"}, want {want ?? "null"}"); Environment.Exit(1); } }
Is(VoteLogic.RoundsLeft(0, 5, 3, true), null);
Is(VoteLogic.RoundsLeft(24, 0, 0, true), 13);
Is(VoteLogic.RoundsLeft(24, 22, 11, true), 2);
Is(VoteLogic.RoundsLeft(24, 14, 12, true), 1);      // 12-2: the next round can end it
Is(VoteLogic.RoundsLeft(24, 14, 12, false), 10);
Is(VoteLogic.RoundsLeft(24, 30, 15, true), 0);      // overtime
Is(VoteLogic.EndVoteDue(null, null, 2, 3), false);
Is(VoteLogic.EndVoteDue(3, null, 2, 3), false); Is(VoteLogic.EndVoteDue(2, null, 2, 3), true);
Is(VoteLogic.EndVoteDue(null, 181, 2, 3), false); Is(VoteLogic.EndVoteDue(null, 180, 2, 3), true); Is(VoteLogic.EndVoteDue(9, 100, 2, 3), true);
var rnd = new Random(5); var w = new Dictionary<string, double> { ["a"] = 1, ["b"] = 3, ["never"] = 0 };
Is(VoteLogic.Pick(w.Keys, k => w[k], 9, rnd).Count, 2);
Is(VoteLogic.Pick(Array.Empty<string>(), _ => 1, 3, rnd).Count, 0); Is(VoteLogic.Pick(w.Keys, k => w[k], 0, rnd).Count, 0);
int b = 0; for (int i = 0; i < 20000; i++) if (VoteLogic.Pick(w.Keys, k => w[k], 1, rnd)[0] == "b") b++;
Is(b is > 14600 and < 15400, true);
Is(VoteLogic.Winner(Array.Empty<string>(), rnd), null);
Is(VoteLogic.Winner(new[] { "x", "y", "x" }, rnd), ("x", 2));
var tie = new HashSet<string>(); for (int i = 0; i < 100; i++) tie.Add(VoteLogic.Winner(new[] { "x", "y", "z", "x", "y" }, rnd)!.Value.Option);
Is(string.Join("", tie.OrderBy(x => x)), "xy");
Is(VoteLogic.Time(125.9), "2:05"); Is(VoteLogic.Time(-4), "0:00");
Console.WriteLine($"{n} checks passed");

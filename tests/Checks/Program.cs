using System.Net.Http.Json;
using System.Text.Json;
using Campuchia;

Member[] roster = [new("h", "Hùng"), new("l", "Lan"), new("m", "Minh"), new("a", "An")];
string[] friends = ["l", "m", "a"];
using var client = args.Length == 1 ? new HttpClient { BaseAddress = new Uri(args[0]) } : null;

void Assert(bool ok, string message)
{
    if (!ok) throw new Exception(message);
}

async Task Check(Expense[] expenses, long[] expectedCosts, long odd, long collect)
{
    var bill = new Bill("h", roster, expenses);
    var result = Calculator.Calculate(bill);
    Assert(result.TotalVnd == expenses.Sum(e => e.AmountVnd), "Paid total");
    Assert(result.HostRemainderVnd == odd && result.CollectVnd == collect, "Rounding or collection");
    Assert(result.Members.Select(m => m.Id).SequenceEqual(roster.Select(m => m.Id)), "Roster order");
    Assert(result.Members.Select(m => m.CostVnd).SequenceEqual(expectedCosts), "Member costs");
    Assert(result.Members[0].ParticipationVnd + odd == expectedCosts[0], "Host participation");
    Assert(result.Members.Sum(m => m.CostVnd) == result.TotalVnd, "Reconcile bill");
    Assert(result.Splits.Length == expenses.Length, "Split count");
    foreach (var (expense, split) in expenses.Zip(result.Splits))
    {
        var n = expense.ParticipantIds.Length;
        Assert(split.ExpenseId == expense.Id && split.RemainderVnd >= 0 && split.RemainderVnd < n, "Split bounds");
        Assert(split.EachVnd * n + split.RemainderVnd == expense.AmountVnd, "Reconcile expense");
    }
    if (client is null) return;
    using var response = await client.PostAsJsonAsync("/api/bills/calculate", bill);
    response.EnsureSuccessStatusCode();
    Assert(response.Headers.CacheControl?.NoStore == true, "Cache control");
    var http = await response.Content.ReadFromJsonAsync<Breakdown>();
    Assert(JsonSerializer.Serialize(http) == JsonSerializer.Serialize(result), "HTTP calculation");
}

await Check([new("1", "Ăn trưa", 600000, ["h","l","m","a"]), new("2", "Karaoke", 360000, ["h","l","m"]),
    new("3", "Kem", 80000, ["l","m"])], [270000,310000,310000,150000], 0, 770000);
await Check([new("1", "Ăn tối", 100000, friends)], [1,33333,33333,33333], 1, 99999);
await Check([new("1", "Ăn tối", 100000, [.. friends.Reverse()])], [1,33333,33333,33333], 1, 99999);
await Check([new("1", "Ăn tối", 100000, ["h","l","m"])], [33334,33333,33333,0], 1, 66666);
await Check([new("1", "Kem", 100001, friends), new("2", "Kem", 100001, friends)], [4,66666,66666,66666], 4, 199998);
await Check([new("1", "Kem", 80000, ["l"])], [0,80000,0,0], 0, 80000);
await Check([new("1", "Kem", 80000, ["h"])], [80000,0,0,0], 0, 0);
await Check([new("1", "Kem", 2, friends)], [2,0,0,0], 2, 0);
await Check([new("1", "Kem", 100001, friends)], [2,33333,33333,33333], 2, 99999);
await Check([new("1", "Kem", 100001, ["l","m"])], [1,50000,50000,0], 1, 100000);
await Check([], [0,0,0,0], 0, 0);

var maxExpenses = Enumerable.Range(0, 9008)
    .Select(i => new Expense(i.ToString(), "Test", 999_999_999_999, ["h"])).ToArray();
try
{
    Calculator.Calculate(new("h", roster, maxExpenses));
    throw new Exception("Accepted an unsafe total");
}
catch (BillError e) when (e.Code == "total_limit") { }

if (client is not null) await RequestChecks.Run(client);
Console.WriteLine(client is null ? "Calculation cases passed." : "Calculation and HTTP cases passed.");

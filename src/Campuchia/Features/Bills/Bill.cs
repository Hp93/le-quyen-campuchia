namespace Campuchia;

public sealed record Bill(string HostId, Member[] Members, Expense[] Expenses);
public sealed record Member(string Id, string Name);
public sealed record Expense(string Id, string Label, long AmountVnd, string[] ParticipantIds);
public sealed record Split(string ExpenseId, long EachVnd, long RemainderVnd);
public sealed record MemberCost(string Id, long ParticipationVnd, long CostVnd);
public sealed record Breakdown(Split[] Splits, MemberCost[] Members, long TotalVnd, long HostRemainderVnd, long CollectVnd);

public sealed class BillError(string path, string code) : Exception(code)
{
    public string Path { get; } = path;
    public string Code { get; } = code;
}

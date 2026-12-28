namespace Campuchia.Tests;

public static class BillCases
{
    public sealed record Example(Expense[] Expenses, long[] Costs, long Remainder, long Collect)
    {
        public Bill Bill => new("h", [new("h", "Hùng"), new("l", "Lan"), new("m", "Minh"), new("a", "An")], Expenses);
    }


    private static readonly Dictionary<string, Example> Examples = new()
    {
        ["Lunch, karaoke and ice cream"] = new([
            new("1", "Ăn trưa", 600000, ["h", "l", "m", "a"]),
            new("2", "Karaoke", 360000, ["h", "l", "m"]),
            new("3", "Kem", 80000, ["l", "m"])
        ], [270000, 310000, 310000, 150000], 0, 770000),
        ["Host excluded"] = new([new("1", "Ăn tối", 100000, ["l", "m", "a"])], [1, 33333, 33333, 33333], 1, 99999),
        ["Reversed order"] = new([new("1", "Ăn tối", 100000, ["a", "m", "l"])], [1, 33333, 33333, 33333], 1, 99999),
        ["Host included"] = new([new("1", "Ăn tối", 100000, ["h", "l", "m"])], [33334, 33333, 33333, 0], 1, 66666),
        ["Separate remainders"] = new([
            new("1", "Kem", 100001, ["l", "m", "a"]),
            new("2", "Kem", 100001, ["l", "m", "a"])
        ], [4, 66666, 66666, 66666], 4, 199998),
        ["One friend"] = new([new("1", "Kem", 80000, ["l"])], [0, 80000, 0, 0], 0, 80000),
        ["Host alone"] = new([new("1", "Kem", 80000, ["h"])], [80000, 0, 0, 0], 0, 0),
        ["Below headcount"] = new([new("1", "Kem", 2, ["l", "m", "a"])], [2, 0, 0, 0], 2, 0),
        ["Changed amount"] = new([new("1", "Kem", 100001, ["l", "m", "a"])], [2, 33333, 33333, 33333], 2, 99999),
        ["Changed selection"] = new([new("1", "Kem", 100001, ["l", "m"])], [1, 50000, 50000, 0], 1, 100000),
        ["Empty bill"] = new([], [0, 0, 0, 0], 0, 0)
    };


    public static TheoryData<string> Names => new(Examples.Keys);

    public static Example Get(string name) => Examples[name];
}

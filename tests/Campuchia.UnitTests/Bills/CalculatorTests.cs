using Campuchia.Tests;

namespace Campuchia.UnitTests;

public class CalculatorTests
{
    [Theory]
    [MemberData(nameof(BillCases.Names), MemberType = typeof(BillCases))]
    public void SplitsEachExpenseAndReconcilesTheBill(string name)
    {
        var example = BillCases.Get(name);

        var bill = example.Bill;

        var result = Calculator.Calculate(bill);

        Assert.Equal(bill.Expenses.Sum(e => e.AmountVnd), result.TotalVnd);

        Assert.Equal(example.Remainder, result.HostRemainderVnd);

        Assert.Equal(example.Collect, result.CollectVnd);

        Assert.Equal(bill.Members.Select(m => m.Id), result.Members.Select(m => m.Id));

        Assert.Equal(example.Costs, result.Members.Select(m => m.CostVnd));

        Assert.Equal(example.Costs[0], result.Members[0].ParticipationVnd + example.Remainder);

        Assert.Equal(result.TotalVnd, result.Members.Sum(m => m.CostVnd));

        Assert.Equal(bill.Expenses.Length, result.Splits.Length);

        foreach (var (expense, split) in bill.Expenses.Zip(result.Splits))
        {
            var count = expense.ParticipantIds.Length;

            Assert.Equal(expense.Id, split.ExpenseId);

            Assert.InRange(split.RemainderVnd, 0, count - 1);

            Assert.Equal(expense.AmountVnd, split.EachVnd * count + split.RemainderVnd);
        }
    }

    [Fact]
    public void RejectsTotalsBeyondTheExactJavaScriptIntegerRange()
    {
        var expenses = Enumerable.Range(0, 9008)
            .Select(i => new Expense(i.ToString(), "Test", 999_999_999_999, ["h"])).ToArray();

        var error = Assert.Throws<BillError>(() => Calculator.Calculate(new("h", [new("h", "Hùng")], expenses)));

        Assert.Equal("total_limit", error.Code);
    }

    [Theory]
    [InlineData(" lan ", "duplicate_name")]
    [InlineData("Hu\u0300ng", "duplicate_name")]
    [InlineData(" ", "name_required")]
    public void ValidatesNormalizedMemberNames(string name, string code)
    {
        var bill = new Bill("h", [new("h", "Hùng"), new("l", "Lan"), new("m", name)], []);

        var error = Assert.Throws<BillError>(() => Calculator.Calculate(bill));

        Assert.Equal("members[2].name", error.Path);

        Assert.Equal(code, error.Code);
    }

    [Theory]
    [InlineData(0, "invalid_amount", "h")]
    [InlineData(1_000_000_000_000, "invalid_amount", "h")]
    [InlineData(100, "selection_required")]
    [InlineData(100, "duplicate_participant", "h", "h")]
    [InlineData(100, "unknown_participant", "other")]
    public void RejectsInvalidExpenseInputs(long amount, string code, params string[] participants)
    {
        var bill = new Bill("h", [new("h", "Hùng")], [new("1", "Kem", amount, participants)]);

        var error = Assert.Throws<BillError>(() => Calculator.Calculate(bill));

        Assert.Equal(code, error.Code);
    }
}

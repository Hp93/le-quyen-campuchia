namespace Campuchia;

public static class Calculator
{
    public static Breakdown Calculate(Bill bill)
    {
        BillValidation.Check(bill);
        var participation = bill.Members.ToDictionary(m => m.Id, _ => 0L);
        var splits = new List<Split>(bill.Expenses.Length);
        long total = 0, rounding = 0, collect = 0;
        checked
        {
            foreach (var e in bill.Expenses)
            {
                total += e.AmountVnd;
                if (total > 9_007_199_254_740_991)
                    throw new BillError("expenses", "total_limit");

                var each = Math.DivRem(e.AmountVnd, e.ParticipantIds.Length, out var remainder);
                foreach (var id in e.ParticipantIds) participation[id] += each;
                rounding += remainder;
                splits.Add(new(e.Id, each, remainder));
            }

            var members = new List<MemberCost>(bill.Members.Length);
            foreach (var m in bill.Members)
            {
                var share = participation[m.Id];
                if (m.Id != bill.HostId) collect += share;
                members.Add(new(m.Id, share, m.Id == bill.HostId ? share + rounding : share));
            }
            return new([.. splits], [.. members], total, rounding, collect);
        }
    }
}

namespace Campuchia;

internal static class BillValidation
{
    public static void Check(Bill bill)
    {
        if (bill.Members is null) throw new BillError("members", "required");
        if (bill.Expenses is null) throw new BillError("expenses", "required");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < bill.Members.Length; i++)
        {
            var path = $"members[{i}]";
            var m = bill.Members[i] ?? throw new BillError(path, "required");
            AddId(ids, m.Id, path + ".id");
            var name = m.Name?.Trim().Normalize();
            if (string.IsNullOrEmpty(name)) throw new BillError(path + ".name", "name_required");
            if (name.Length > 48) throw new BillError(path + ".name", "name_length");
            if (!names.Add(name)) throw new BillError(path + ".name", "duplicate_name");
        }
        if (!ids.Contains(bill.HostId)) throw new BillError("hostId", "unknown_host");

        var expenseIds = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < bill.Expenses.Length; i++)
        {
            var path = $"expenses[{i}]";
            var e = bill.Expenses[i] ?? throw new BillError(path, "required");
            AddId(expenseIds, e.Id, path + ".id");
            var label = e.Label?.Trim();
            if (string.IsNullOrEmpty(label)) throw new BillError(path + ".label", "label_required");
            if (label.Length > 60) throw new BillError(path + ".label", "label_length");
            if (e.AmountVnd is < 1 or > 999_999_999_999) throw new BillError(path + ".amountVnd", "invalid_amount");
            var selection = path + ".participantIds";
            if (e.ParticipantIds is not { Length: > 0 }) throw new BillError(selection, "selection_required");
            var selected = new HashSet<string>(StringComparer.Ordinal);
            foreach (var id in e.ParticipantIds)
            {
                if (!ids.Contains(id)) throw new BillError(selection, "unknown_participant");
                if (!selected.Add(id)) throw new BillError(selection, "duplicate_participant");
            }
        }
    }

    private static void AddId(HashSet<string> ids, string id, string path)
    {
        if (string.IsNullOrWhiteSpace(id)) throw new BillError(path, "required");
        if (!ids.Add(id)) throw new BillError(path, "duplicate_id");
    }
}

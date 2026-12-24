# E01 · Split one bill

**Proposed solution** · [Delivery plan](../../EPICS.md#e01--split-one-bill) · [Product rules](../../Bill-Sharing-Spec-v0.2.md) · [Vietnamese mockup](../../mockups/index.html) · [Acceptance checks](acceptance.md)

The host enters names and expenses on one screen, checks how much each person owes and sees exactly how much to collect. The bill lives in the current browser tab. **Reloading the page discards it.** Show this warning before the host starts entering data.

## Architecture

Run **one Linux Docker container** with C# and ASP.NET Core Minimal APIs on [.NET 10 LTS](https://dotnet.microsoft.com/en-us/platform/support/policy/dotnet-core). Serve the HTML, CSS, JavaScript and calculation endpoint from the same process. The running application needs no Node.js process, database, cache, queue or background worker.

```text
Browser tab                                  Docker container
  Vietnamese editor       GET /             ASP.NET Core
  In-memory bill          <---------------- static files
  Local share preview
  Proposed change         POST /api/bills/calculate
                          ----------------> validate → calculate in C#
  Bill + breakdown        <---------------- totals or field errors
```

| Decision | Reason and trade-off |
| --- | --- |
| Keep C# for the back end | The team already knows it. E02 can call the same calculation code when saving drafts. A language change would need a measured resource benefit to justify maintaining a second stack. |
| Use plain browser modules | The screen needs forms, checkboxes and expandable rows. Reuse the mockup's layout and Vietnamese wording. Leave out its demo data, storage and payment simulation. |
| Preview locally and check each submitted change on the server | Typing and toggling checkboxes make no requests. A submitted edit needs connectivity and sends the complete bill to the server. This keeps the server stateless and the calculation easy to test. |
| Keep the tab as the only owner of the draft | No session cookie, server-side dictionary, browser storage or volume. Tabs are independent. A container restart leaves an open tab able to retry. A reload starts over. |

### One change at a time

1. Keep the last accepted bill and its result together. Open the form with a separate working copy. Cancel discards that copy.
2. On submit, build a candidate bill with the addition, replacement or deletion applied once. Disable further submissions while awaiting the result. Send the candidate as JSON.
3. On success, replace the accepted bill and result together. Re-render all totals and expanded rows from that result. On validation failure, focus the first invalid field. On connection failure, keep the form and previous totals visible and offer **Thử lại** with the same candidate.

The server discards the bill after responding. Repeating the same request produces the same result. The client sends only the inputs needed to calculate the bill.

## Host screen

Use the mockup's editor and expandable breakdowns. Replace the mockup's fixed host name with the name entered on this screen. Put **Dữ liệu sẽ mất khi bạn tải lại hoặc đóng trang.** near the top.

| Area | Interaction |
| --- | --- |
| **Thành viên** | Enter the host once, mark them **Chủ nhóm** and keep them first. **Thêm người** appends a friend with a new tab-local ID. Names and list positions never serve as IDs. |
| **Khoản chi** | **Thêm khoản chi** opens **Tên khoản chi** and **Số tiền (₫)** with every current member checked. **Chọn tất cả** and **Bỏ chọn tất cả** affect this form only. Show **Cùng chia (N)**, **Mỗi người** and **Phần lẻ người tạo nhóm chịu**. With no selection, hide the numbers and prompt **Chọn ít nhất một người để chia tiền.** |
| **Sửa khoản chi** / **Xóa khoản chi** | Open the stored selection, including any host exclusion. A friend added later starts unchecked on earlier expenses. Confirm deletion before recalculating. Deleting the last item returns all totals to zero. |
| **Phần chia từng người** | Show everyone in roster order, including anyone with zero cost. Expand a name to see each relevant expense, its amount, selected names and individual share. Show a host remainder even on a line the host did not join. |
| **Tổng chi** / **Còn phải thu** | Show total paid and the sum owed by friends. Break the host's cost into **Phần tham gia** and **Phần lẻ người tạo nhóm chịu**. Show the combined cost once. |

Format money as **310.000 ₫**. Use labelled controls, visible keyboard focus and a polite live region for the preview. Wrap long names at 360 px without pushing amounts off screen. Do not show sign-in, event IDs, saved-draft indicators, sharing, settlement or QR controls.

## Calculation contract

Serve `POST /api/bills/calculate` with `application/json`. Each call carries a complete candidate, including the first host with no expenses. IDs are opaque strings unique within their respective lists. One required `hostId` identifies the only payer. An expense's `participantIds` is a snapshot of who shared it.

**Request** · The host pays for three friends and does not participate.

```json
{
  "hostId": "h",
  "members": [
    { "id": "h", "name": "Hùng" },
    { "id": "l", "name": "Lan" },
    { "id": "m", "name": "Minh" },
    { "id": "a", "name": "An" }
  ],
  "expenses": [
    { "id": "e1", "label": "Ăn tối", "amountVnd": 100000, "participantIds": ["l", "m", "a"] }
  ]
}
```

**Response** · `200 OK`. Join each split to its input by expense ID to render the breakdown. The host's `costVnd` already includes rounding.

```json
{
  "splits": [
    { "expenseId": "e1", "eachVnd": 33333, "remainderVnd": 1 }
  ],
  "members": [
    { "id": "h", "participationVnd": 0, "costVnd": 1 },
    { "id": "l", "participationVnd": 33333, "costVnd": 33333 },
    { "id": "m", "participationVnd": 33333, "costVnd": 33333 },
    { "id": "a", "participationVnd": 33333, "costVnd": 33333 }
  ],
  "totalVnd": 100000,
  "hostRemainderVnd": 1,
  "collectVnd": 99999
}
```

### Validation and errors

Validate before division. The browser gives immediate feedback and the API independently checks every request. The following length and number limits are proposed defaults based on the mockup.

- Require nonblank, unique IDs and a host present in the roster. Trim names, normalize to Unicode NFC and compare case-insensitively with accents preserved. Reject empty or duplicate names, including the host's. Allow 48 characters for names and 60 for trimmed, nonblank expense labels. Expense labels may repeat.
- Accept positive whole đồng up to 12 digits per expense. The form accepts `120000` or correctly grouped `120.000`. Validate the entire string before stripping grouping dots. Reject fractions, signs, exponents and malformed groups. Send unformatted JSON integers.
- Require at least one distinct, known participant per expense. Reject repeated or unknown IDs. Allow the host alone, a single friend, or any other nonempty subset.
- Use checked C# `long` arithmetic. Reject a bill total above `9,007,199,254,740,991` so all returned numbers remain exact in JavaScript. Reject overflow without changing the accepted bill.

Return `400` for malformed JSON or invalid fields. For field errors use a path and a stable code, for example `{"errors":[{"path":"expenses[0].participantIds","code":"selection_required"}]}`. Map codes to Vietnamese beside the relevant control. Reject bodies over a proposed 256 KiB with `413` and explain the limit in Vietnamese. Never accept a partial calculation. Keep bill content out of URLs and logs, return `Cache-Control: no-store` on calculations and render user labels as text.

### Calculation rules

Implement a pure C# function over the validated bill. Start all accumulators at zero on every call. The browser preview needs only the quotient and remainder for the open expense.

```text
for each expense:
    n = count(participantIds)
    each = amountVnd div n
    remainder = amountVnd mod n
    add each to participationVnd for each selected ID
    add remainder to hostRemainderVnd
    add amountVnd to totalVnd
    emit the expense ID, each and remainder

costVnd for each friend = their participationVnd
costVnd for the host    = host participationVnd + hostRemainderVnd
collectVnd              = sum of friend costs
```

The host counts toward `n` only when selected. A zero quotient is valid. Check `each × n + remainder = amountVnd` for each expense and `host cost + collectVnd = totalVnd` for the bill. Work grows with the number of members, expenses and selected IDs. The result needs only one row per expense and member.

## Deployment and resource use

Use a [multi-stage .NET build](https://learn.microsoft.com/en-us/aspnet/core/host-and-deploy/docker/building-net-docker-images?view=aspnetcore-10.0). Publish Release with `mcr.microsoft.com/dotnet/sdk:10.0`, then copy the published app into `mcr.microsoft.com/dotnet/aspnet:10.0`. Run as a non-root user on port 8080. Include only the application and its static files. Expose `GET /healthz` returning `200` without touching any bill.

Once the Dockerfile exists, run these proposed local checks from the repository root.

```powershell
docker build -t campuchia:e01 .
docker run -d --name campuchia-e01 -p 127.0.0.1:8080:8080 --cpus=0.5 --memory=128m campuchia:e01
Invoke-WebRequest http://127.0.0.1:8080/healthz
docker stats campuchia-e01
```

**0.5 CPU and 128 MiB are trial [Docker limits](https://docs.docker.com/engine/containers/resource_constraints/)** for the application container only. Actual usage and minimum host requirements are unknown. Start with a single instance, no polling and no idle jobs. [Measure idle and active usage](acceptance.md#container-check) before choosing deployment limits. Keep this unauthenticated calculator local by default.

## What changes in E02

When drafts must survive a reload, add owner authentication and save validated inputs in **SQLite** using `Microsoft.Data.Sqlite`. Keep the C# calculator independent of HTTP and SQL. Assign permanent member IDs on the server, reserving `000` for the host. Save the event, members, expenses and participant links in one transaction. Recompute totals from those records.

Mount a persistent local Docker volume at `/data` for the database directory. Plan migrations, backups and a restore test before relying on saved bills. [SQLite allows one writer at a time](https://www.sqlite.org/whentouse.html), a reasonable fit for a single host and short writes. Revisit a server database such as PostgreSQL if concurrent writes cause contention or several machines must share the data. There is no current need for Redis.

## Implementation order

1. Write the [calculation tests](acceptance.md#calculation-cases) and the pure C# calculator.
2. Add the stateless endpoint, validation and request tests.
3. Build the Vietnamese editor, preview and breakdowns against that endpoint.
4. Package the container and run the browser and resource checks. Finish E01 before introducing stored events.

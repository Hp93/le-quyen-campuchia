# Campuchia · Product specification

Campuchia is a mobile-friendly Vietnamese website for events where **one host pays every expense**. Friends check their shares and repay the host outside Campuchia. The app records money received and returned. Multiple payers, unequal splits and transfers between friends are outside this release. It supports equal splits in whole VND, one personal TPBank recipient per environment and one designated Google account.

[Technical design](solution.md) · [Setup and operation](../README.md)

## Create and share an event

1. The host signs in, creates a private draft and saves it on the server. The date defaults to today in Vietnam. The host can customize the unique four-character event code until first publication.
2. Add friends with distinct names. Renaming preserves identity and history. New friends join only expenses the host selects for them. Removing someone redistributes their shares among the remaining participants. Keep at least one participant on each expense and retain former members’ payment and refund history.
3. Enter a label, positive whole-VND amount and participants for each expense. Everyone starts selected. The host may opt out. Preview the split before saving. A concurrent change requires a fresh look at the saved figures.
4. Preview **Bạn bè** and turn on sharing after saving at least one expense. Each payable friend needs a valid payment request. The permanent link, such as `/s/TAP1`, shows the latest saved bill.
5. Turn sharing off to block public access. Restoring it reuses the same link. Loss of payment readiness also hides a payable bill until readiness returns. A bill with only refunds, reviews or zero balances can still be shared.

**Anyone who knows or guesses the code** can view all names, balances, payment statuses and expanded expense breakdowns, including host rounding. They can see payment references and open any available QR with full recipient details. Anyone can pay for someone else. Only the host can edit the bill, confirm payments or view private evidence and reasons.

## Split each expense independently

Divide the amount by the number selected and round down. The host covers the remainder separately, even when excluded. For example, splitting 100,000 among three friends gives each 33,333 and costs the host 1. If the host is one of the three, the host covers 33,334 and collects 66,666.

| Expense | Paid by host | Host's share | Lan | Minh | An |
| --- | ---: | ---: | ---: | ---: | ---: |
| Lunch | 600,000 | 150,000 | 150,000 | 150,000 | 150,000 |
| Karaoke | 360,000 | 120,000 | 120,000 | 120,000 | 0 |
| Ice cream | 80,000 | 0 | 40,000 | 40,000 | 0 |
| **Total** | **1,040,000** | **270,000** | **310,000** | **310,000** | **150,000** |

The host initially expects **770,000** back. Lan and Minh owe the same amount. Their messages differ so that one transfer clears only the intended person's balance.

## Settle and correct balances

For each friend, **net repaid** is confirmed payments less recorded refunds, excluding reversed entries. Subtract net repaid from their current share. A positive result is due to the host. A negative result is due to the friend. Show collection and refund totals separately across people.

- **Bank transfer.** Open **Mã QR**, check the beneficiary, account, exact amount and fixed message, then scan or save the image for a banking app. The reference identifies whose balance to clear. A guest cannot confirm payment. If confirmation is delayed, check the status or contact the host before sending more money.
- **Manual payment.** The host can record the full current balance in cash or by verified bank transfer, including on private drafts. Record the time, method, private reason and optional bank reference.
- **Corrections.** Preview changes to expenses or member removals on published events and drafts with payment history or reviews. Preserve prior receipts. Replace affected requests and collect only the remaining balance.
- **Refund.** Return the full excess outside the app, then record it with the method, time and reason. Show pending refunds to the group, including those owed to former members.
- **Recording mistake.** Reverse an eligible manual payment or refund with a reason. Keep the original in history. A reversal cannot make net repaid negative. Automatic payments cannot be reversed manually.

After Lan pays 310,000, the group still owes 460,000. Two independent changes illustrate the difference between a correction and a partial payment.

| Change to the example | Result |
| --- | --- |
| Add a 120,000 taxi for the host, Lan and Minh | Lan owes another 40,000. Minh owes 350,000. An keeps the same request. |
| Reduce karaoke to 270,000 | Lan’s share falls to 280,000. The host owes her 30,000. If her share later rises to 300,000, she owes 20,000 after the refund, or is still owed 10,000 if the refund is pending. |

## Incoming transfers

The host links TPBank in SePay, then verifies the recipient, API access and signed delivery in Campuchia. Test and Live use separate settings. Test images carry a warning against sending real money. Campuchia never initiates a transfer.

| Observation | Result |
| --- | --- |
| One current request, correct account, exact outstanding amount | Credit once and remove the QR. |
| Smaller amount, or an eligible payment against a replaced request | Hold for review, credit zero and suspend collection for that friend. Two transfers of 200,000 and 110,000 cannot settle a 310,000 request. |
| More than the requested or outstanding amount | Ignore the transfer. Host and payer resolve it externally. The host can then record the verified full balance manually. |
| Ambiguous or missing reference, wrong account, outgoing transfer, already settled request or completed event | Leave balances unchanged. |

A hold shows **Đang kiểm tra** and blocks further settlement for that friend. **The current release has no in-app resolution workflow.** The intended future options are to record full settlement once or record return of the uncredited money and issue a new request for the outstanding balance. Returning uncredited money is distinct from refunding a prior payment.

## Finish or reopen

On a completed event’s shared page, members see a thank-you message and a brief confetti animation. Reduced-motion preferences suppress the animation.

Recording the last outstanding payment automatically finishes the event when no refunds or payment reviews remain. The host can also choose **Hoàn tất sự kiện** at any time. Completion stops collection even with outstanding balances, refunds or reviews. It preserves the bill, history and sharing setting. **Mở lại sự kiện** resumes editing and collection. Open references can be used again when the outstanding amount and receiving account still match. Switching sharing off alone leaves previously issued requests eligible for incoming transfers.

**Open decision.** The release has no agreed retention period for settled events or automatic expiry for shared links. The host can switch off sharing independently of completion.

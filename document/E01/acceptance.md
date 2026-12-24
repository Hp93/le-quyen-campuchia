# E01 · Acceptance checks

[Solution](solution.md) · [Epic](../../EPICS.md) · [Product acceptance tests](../../Bill-Sharing-Spec-v0.2.md#8-acceptance-tests) · [Execution results](results.md)

These are planned checks. Run each calculation case through the C# calculator and the HTTP endpoint. Repeat the numbered cases in the Vietnamese UI. Use **Hùng** as the host, then add **Lan**, **Minh** and **An** in that order. Each case starts with an empty expense list unless it explicitly edits another case.

## Calculation cases

### 02 and 03 · Lunch, karaoke and ice cream

Enter the following expenses. Keep everyone checked for lunch, uncheck An for karaoke, then use **Bỏ chọn tất cả** and select only Lan and Minh for ice cream. Hùng pays all three bills.

| Expense | Paid (VND) | Hùng | Lan | Minh | An | Host rounding |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Ăn trưa | 600,000 | 150,000 | 150,000 | 150,000 | 150,000 | 0 |
| Karaoke | 360,000 | 120,000 | 120,000 | 120,000 | 0 | 0 |
| Kem | 80,000 | 0 | 40,000 | 40,000 | 0 | 0 |
| **Total** | **1,040,000** | **270,000** | **310,000** | **310,000** | **150,000** | **0** |

Verify **Tổng chi 1.040.000 ₫** and **Còn phải thu 770.000 ₫**. Expand Lan to check all three lines and An to check lunch alone. The ice cream split must list exactly two friends. Test 02 covers calculation here. Reload recovery belongs to E02.

### 04, 21 and 22 · Rounding and selection

Numbers are in whole VND. The three friends are Lan, Minh and An. The host's cost includes their participation and all remainders.

| Case | Expense amounts | Selected on each | Each per expense | Host participation | Host rounding | Host cost | Collect |
| --- | ---: | --- | ---: | ---: | ---: | ---: | ---: |
| 04 | 100,000 | Three friends | 33,333 | 0 | 1 | 1 | 99,999 |
| 21 | 100,000 | Hùng, Lan, Minh | 33,333 | 33,333 | 1 | 33,334 | 66,666 |
| 22 | 2 × 100,001 | Three friends | 33,333 | 0 | 4 | 4 | 199,998 |
| One friend | 80,000 | Lan | 80,000 | 0 | 0 | 0 | 80,000 |
| Host alone | 80,000 | Hùng | 80,000 | 80,000 | 0 | 80,000 | 0 |
| Below headcount | 2 | Three friends | 0 | 0 | 2 | 2 | 0 |

- In 04, reverse the participant order and compare by member ID. The host still bears 1 ₫ and is absent from the three selected names.
- In 22, verify each receipt contributes 2 ₫ of rounding and each friend owes 66,666 ₫. Combining the amounts before division would give the wrong answer.
- For every case, assert that the remainder lies between zero and the selected count minus one. Reconcile every expense separately, then check that all member costs sum to the total paid. Compare the form preview with the returned split.

### Recalculate after a change

1. Start with 04. Edit the amount to 100,001. The host now absorbs 2 and the amount to collect stays 99,999.
2. Edit that same expense to select Lan and Minh only. Each owes 50,000. An owes zero. The host absorbs 1. Collect 100,000.
3. Cancel an edit and verify the result is unchanged. Confirm deletion of the expense. All four people remain and every total returns to zero.

## Validation and interaction

| Check | Expected outcome |
| --- | --- |
| Add a blank name, a second host, ` lan ` after Lan or a decomposed Unicode spelling of Hùng | Reject each attempt. Keep one host and distinct normalized names. Accept distinct names such as Minh P. and Minh T. |
| Add a fifth person after entering the three example expenses | Old selections and totals remain unchanged. All five start checked on a new expense. Editing lunch still selects the original four. |
| 05 · Clear the selection, then choose **Chọn tất cả** | Empty selection blocks submit and hides the preview amounts. Selecting all restores the count and preview. |
| 05 · Try an empty label, `0`, `-1`, `1.5`, `1,5`, `1e3`, `12.34` or a 13-digit amount | Show a Vietnamese field error. Keep the previous bill intact. Both `120000` and `120.000` preview as 120.000 ₫ for one participant. |
| Submit the [sample request](solution.md#calculation-contract) directly, then repeat it | Both responses match the sample. No expense is duplicated. |
| Send an unknown host, duplicate member or expense ID, repeated or foreign participant ID, empty selection, blank label or fractional amount directly | Each invalid request returns `400`. Field errors identify the failing input. No partial totals are returned. Exercise the arithmetic overflow guard separately in a unit test. |
| Submit a request larger than 256 KiB | Return `413`. Preserve the working copy and explain the size limit. |
| Double-click submit, then simulate a failed request on the next edit | One expense is added. The failed edit retains its form and old totals. **Thử lại** applies the change once. |
| Open another tab and reload the first | Each new page starts empty. No bill appears in local storage, session storage, URLs or server logs. The loss-on-reload warning is visible. |
| Use only the keyboard, then try a 360 px viewport with a long accented name | All controls and breakdowns are reachable, focus is visible and amounts remain readable without horizontal scrolling. No sign-in, share or payment actions appear. |

## Container check

Use the [proposed Docker commands](solution.md#deployment-and-resource-use) after implementation. Record the build, host architecture, CPU quota and memory limit alongside the results.

1. Start the single container with no mounted data volume or external services. Verify `GET /healthz` and the editor both return `200`.
2. Use [docker stats](https://docs.docker.com/reference/cli/docker/container/stats/) to sample CPU and memory for 60 seconds at idle. Verify the open tab sends no background requests.
3. Submit the three-expense example 100 times sequentially and check each response. Record observed peak memory, CPU and response times. Repeat the edit and delete flow in the browser.
4. Restart the container with the tab open. Retry the current bill and verify identical totals. Inspect logs for bill data and check for crashes or out-of-memory exits.
5. If the trial limits work, lower one at a time and repeat. Choose the smallest limits that leave headroom for startup and interactive use. If a run fails, record the failure and profile before choosing new limits.

E01 is ready when the calculation, API, browser and container checks pass and the measured limits are recorded. No saved event or payment integration is needed.

"""Run against the isolated HTTPS fixture started by Campuchia.IntegrationTests --serve-drafts."""
import argparse
from datetime import datetime, timedelta, timezone
import hashlib
import hmac
import json
import re
import time
import unicodedata
import uuid

from playwright.sync_api import expect, sync_playwright

parser = argparse.ArgumentParser()
parser.add_argument("--channel", default="msedge")
parser.add_argument("--qr-only", action="store_true")
parser.add_argument("--decode-qr", action="store_true", help="Decode downloaded PNGs with Pillow and zxing-cpp")
args = parser.parse_args()
base = "https://127.0.0.1:50679"
events = base + "/api/host/events"


def login(context, subject):
    context.add_cookies([{"url": base, "name": "g_csrf_token", "value": "paired"}])
    response = context.request.post(base + "/auth/google",
                                    form={"credential": subject, "g_csrf_token": "paired"},
                                    max_redirects=0)
    assert response.status == 302, (response.status, response.text())
    return {"X-CSRF-TOKEN": context.request.get(base + "/api/host/session").json()["token"]}


def check_access(browser):
    first = browser.new_context(ignore_https_errors=True)
    second = browser.new_context(ignore_https_errors=True)
    api = first.request
    assert api.get(events).status == 401
    assert api.post(events, data={}).status == 401
    assert api.get(base + "/index.html").url.endswith("/sign-in")
    assert api.post(base + "/auth/google", form={"credential": "fixture-a"}).status == 400
    first.add_cookies([{"url": base, "name": "g_csrf_token", "value": "paired"}])
    assert api.post(base + "/auth/google", form={"credential": "denied", "g_csrf_token": "paired"}).status == 403
    a = login(first, "fixture-a")
    b = login(second, "fixture-b")
    payload = {"createKey": str(uuid.uuid4()), "code": "ABC1",
               "title": "Private", "date": "2026-12-24"}
    assert api.post(events, data=payload).status == 403
    assert api.post(events, headers=a, data={**payload, "accountId": 2}).status == 400
    assert api.post(events, headers=a, data={**payload, "name": "Other"}).status == 400
    draft = api.post(events, headers=a, data=payload).json()
    url = events + "/" + str(draft["id"])
    assert api.post(events, headers=a, data=payload).json()["id"] == draft["id"]
    assert second.request.get(url).status == 404
    assert second.request.get(base + "/events/" + str(draft["id"])).status == 404
    assert second.request.post(url + "/changes", headers=b, data={"kind": "addMember", "revision": 1, "name": "X"}).status == 404
    assert second.request.post(events, headers=b, data=payload).status == 400
    other = second.request.post(events, headers=b, data={**payload, "code": "ABC2"}).json()
    assert other["id"] != draft["id"]
    assert [row["id"] for row in api.get(events).json()] == [draft["id"]]
    assert [row["id"] for row in second.request.get(events).json()] == [other["id"]]
    change = {"revision": 1, "kind": "addExpense", "label": "Max",
              "amount": 999999999999, "participantIds": [draft["bill"]["hostId"]]}
    for invalid in ({"participantIds": [other["bill"]["hostId"]]}, {"participantIds": []},
                    {"amount": 1.5}, {"amount": 0}, {"amount": 1000000000000}):
        assert api.post(url + "/changes", headers=a, data={**change, **invalid}).status == 400
    assert api.post(url + "/changes", headers=a, data=change).status == 200
    assert api.post(url + "/changes", headers=a, data=change).status == 409
    assert api.get(url).json()["bill"]["expenses"][0]["amount"] == 999999999999
    edited = api.post(url + "/changes", headers=a, data={
        "kind": "details", "revision": 2, "code": "abc3", "title": "New", "date": "2026-12-25"
    }).json()
    assert edited["code"] == "ABC3"
    assert api.post(events, headers=a, data=payload).json() == edited
    assert api.post(url + "/changes", headers=a, data={
        "revision": 3, "kind": "removeMember", "id": draft["bill"]["hostId"]
    }).status == 400
    state = first.storage_state()
    assert api.post(base + "/api/host/sign-out", headers=a, data={}).status == 204
    replay = browser.new_context(ignore_https_errors=True, storage_state=state)
    assert replay.request.get(url).status == 401
    replay.close()
    first.close()
    second.close()


def run(page):
    login(page.context, "fixture-a")
    page.goto(base)
    page.set_default_timeout(5000)
    errors = []
    posts = []
    page.on("pageerror", lambda error: errors.append(str(error)))
    page.on("request", lambda req: posts.append(req.post_data_json) if req.method == "POST" else None)
    loc = page.locator
    dialog = loc("#editor")
    expect(loc("#create")).to_be_visible()
    loc("#create").click()
    loc("#title").fill("Đi chơi")
    loc("#code").fill("tap1")
    expect(loc("#example")).to_contain_text("CPCTAP100101")
    expect(loc("#name")).not_to_be_visible()
    expect(loc("#host-note")).to_contain_text("Hùng là người tạo nhóm")
    loc("#submit").click()
    expect(loc("#event-title")).to_have_text("Đi chơi")
    expect(loc("#roster .host-tag")).to_have_text("Hùng (Bạn) · 000")
    event_url = page.url

    def submit():
        with page.expect_response(lambda r: r.url.endswith("/changes")) as sent:
            loc("#submit").click()
        assert sent.value.status == 200
        expect(dialog).not_to_be_visible()
        return sent.value.json()["result"]

    def add_person(name):
        loc("#add-member").click()
        loc("#name").fill(name)
        submit()

    def check_totals(total, collect):
        expect(loc("#total")).to_have_text(total + " ₫")
        expect(loc("#collect")).to_have_text(collect + " ₫")

    def start_expense(label, amount, selected):
        before = len(posts)
        loc("#add-expense").click()
        loc("#label").fill(label)
        loc("#amount").fill(amount)
        expect(loc("#participants :checked")).to_have_count(int(loc("#member-count").inner_text()))
        if selected is not None:
            loc("#none").click()
            for name in selected:
                page.get_by_role("checkbox", name=name, exact=True).check()
        assert len(posts) == before

    def check_preview(each, odd):
        expect(loc("#preview b")).to_have_text([each + " ₫", odd + " ₫"])

    def delete_first():
        loc(".expense").first.click()
        loc("#delete").click()
        expect(page.get_by_role("heading", name="Xóa khoản chi?")).to_be_visible()
        submit()

    def compare_preview(index=-1):
        preview = [int(v.replace(".", "").split()[0]) for v in loc("#preview b").all_text_contents()]
        split = submit()["splits"][index]
        assert preview == [split["eachVnd"], split["remainderVnd"]]

    for n in ["Lan", "Minh", "An"]:
        add_person(n)
    loc("#add-member").click()
    for n in [" lan ", unicodedata.normalize("NFD", "Hùng")]:
        loc("#name").fill(n)
        loc("#submit").click()
        expect(loc("#name-error")).to_have_text("Tên này đã có trong nhóm.")
    page.keyboard.press("Escape")

    start_expense("Ăn trưa", "600000", None)
    check_preview("150.000", "0")
    compare_preview()
    start_expense("Karaoke", "360000", None)
    page.get_by_role("checkbox", name="An", exact=True).uncheck()
    compare_preview()
    start_expense("Kem", "80000", ["Lan", "Minh"])
    compare_preview()
    check_totals("1.040.000", "770.000")
    expect(loc("summary b")).to_have_text(["270.000 ₫", "310.000 ₫", "310.000 ₫", "150.000 ₫"])
    page.reload()
    check_totals("1.040.000", "770.000")
    loc("#events-link").click()
    row = loc("tr").filter(has_text="Đi chơi")
    expect(row).to_contain_text("0/3")
    expect(row).to_contain_text("770.000 ₫")
    assert page.evaluate("document.documentElement.scrollWidth <= innerWidth")
    row.locator("a").press("Enter")
    check_totals("1.040.000", "770.000")
    desktop = page.context.new_page()
    desktop.set_viewport_size({"width": 1280, "height": 800})
    desktop.goto(base)
    desktop.locator("tr").filter(has_text="Đi chơi").click()
    expect(desktop.locator("#total")).to_have_text("1.040.000 ₫")
    desktop.close()
    for index, count in [(1, 3), (3, 1)]:
        summary = loc("#roster details[data-member] > summary").nth(index)
        summary.focus()
        page.keyboard.press("Enter")
        expect(loc("#roster details[data-member]").nth(index).locator(".detail")).to_have_count(count)
    lan = loc('#roster [data-member="001"]')
    expect(lan.locator(".detail small").last).to_have_text("· 80.000 ₫ / 2 người")
    expect(lan.locator(".detail .amount").last).to_have_text("40.000 ₫")
    expect(lan.locator(".breakdown-total")).to_contain_text("Tổng phần chia")
    expect(lan.locator(".breakdown-participants p").last).not_to_be_visible()
    lan.locator(".breakdown-participants summary").click()
    expect(lan.locator(".breakdown-participants p").last).to_have_text("Kem · Lan, Minh")
    long_name = "Nguyễn" * 8
    add_person(long_name)
    check_totals("1.040.000", "770.000")
    expect(lan).to_have_attribute("open", "")
    expect(lan.locator(".breakdown-participants")).to_have_attribute("open", "")
    loc(".expense").first.click()
    expect(loc("#participants :checked")).to_have_count(4)
    expect(page.get_by_role("checkbox", name=long_name)).not_to_be_checked()
    loc("#cancel").click()
    start_expense("", "", None)
    loc("#submit").click()
    expect(loc("#label")).to_be_focused()
    loc("#label").fill("Test")
    before = len(posts)
    for value in ["0", "-1", "1.5", "1,5", "1e3", "12.34", "1000000000000"]:
        loc("#amount").fill(value)
        loc("#submit").click()
        expect(loc("#amount")).to_be_focused()
        expect(loc("#amount-error")).to_contain_text("số tiền nguyên dương")
    loc("#none").click()
    expect(loc("#preview b")).to_have_count(0)
    expect(loc("#preview")).to_have_text("Chọn ít nhất một người để chia tiền.")
    loc("#amount").fill("120000")
    loc("#submit").click()
    expect(loc("#participants input").first).to_be_focused()
    loc("#all").click()
    check_preview("24.000", "0")
    loc("#none").click()
    page.get_by_role("checkbox", name=long_name).check()
    for value in ["120000", "120.000"]:
        loc("#amount").fill(value)
        check_preview("120.000", "0")
    assert len(posts) == before
    assert page.evaluate("document.documentElement.scrollWidth <= innerWidth")
    assert loc("#editor").evaluate("e => e.scrollWidth <= e.clientWidth")
    def oversized(route):
        response = route.fetch(post_data=route.request.post_data + " " * 262144)
        assert response.status == 413
        route.fulfill(response=response)
    page.route("**/changes", oversized, times=1)
    loc("#submit").click()
    expect(loc("#form-error")).to_contain_text("256 KiB")
    expect(loc("#amount")).to_have_value("120.000")
    check_totals("1.040.000", "770.000")
    loc("#cancel").click()
    for _ in range(3):
        delete_first()
    check_totals("0", "0")
    page.reload()
    loc(".edit-member").last.click()
    loc("#delete").click()
    submit()

    friends = ["Lan", "Minh", "An"]
    start_expense("Ăn tối", "100000", friends)
    check_preview("33.333", "1")
    before = len(posts)
    loc("#submit").evaluate("button => { button.click(); button.click(); }")
    expect(dialog).not_to_be_visible()
    assert len(posts) == before + 1
    check_totals("100.000", "99.999")
    loc("summary").first.click()
    host_detail = loc('#roster [data-member="000"] .breakdown')
    expect(host_detail.locator(".detail small")).to_have_text("· 100.000 ₫ / 3 người")
    expect(host_detail).to_contain_text("Phần lẻ người tạo nhóm chịu1 ₫")

    # Retain old totals and retry exactly the same candidate after transport failure.
    loc(".expense").click()
    expect(page.get_by_role("checkbox", name="Hùng")).not_to_be_checked()
    loc("#amount").fill("100001")
    def lose_response(route):
        assert route.fetch().ok
        route.abort()
    page.route("**/changes", lose_response, times=1)
    loc("#submit").click()
    expect(loc("#submit")).to_have_text("Thử lại")
    check_totals("100.000", "99.999")
    check_preview("33.333", "2")
    loc("#submit").click()
    expect(loc("#conflict")).to_be_visible()
    assert posts[-1] == posts[-2]
    loc("#cancel").click()
    check_totals("100.001", "99.999")
    loc(".expense").click()
    page.get_by_role("checkbox", name="An", exact=True).uncheck()
    compare_preview()
    check_totals("100.001", "100.000")
    expect(loc("summary b")).to_have_text(["1 ₫", "50.000 ₫", "50.000 ₫", "0 ₫"])
    loc(".expense").click()
    loc("#amount").fill("123")
    loc("#cancel").click()
    check_totals("100.001", "100.000")
    delete_first()
    check_totals("0", "0")

    # Reach the expense controls from the restored focus using only the keyboard.
    page.keyboard.press("Enter")
    expect(loc("#label")).to_be_focused()
    page.keyboard.insert_text("Vé xe")
    page.keyboard.press("Tab")
    page.keyboard.insert_text("4000")
    for control in ["#all", "#none", "#participants input", "#cancel", "#submit"]:
        target = loc(control).first
        for _ in range(10):
            page.keyboard.press("Tab")
            if target.evaluate("e => e === document.activeElement"):
                break
        expect(target).to_be_focused()
    page.keyboard.press("Enter")
    expect(dialog).not_to_be_visible()
    check_totals("4.000", "3.000")
    delete_first()

    for amount, selection, repeat, each, odd, collect in [
        ("100000", ["Hùng", "Lan", "Minh"], 1, "33.333", "1", "66.666"),
        ("100001", friends, 2, "33.333", "2", "199.998"),
        ("80000", ["Lan"], 1, "80.000", "0", "80.000"),
        ("80000", ["Hùng"], 1, "80.000", "0", "0"),
        ("2", friends, 1, "0", "2", "0")
    ]:
        for _ in range(repeat):
            start_expense("Kem", amount, selection)
            check_preview(each, odd)
            compare_preview()
        expect(loc("#collect")).to_have_text(collect + " ₫")
        for _ in range(repeat):
            delete_first()
    loc(".edit-member").nth(1).click()
    loc("#name").fill("Minh P.")
    submit()
    expect(loc('#roster [data-member="002"]')).to_contain_text("Minh P. · 002")
    loc(".edit-member").nth(2).click()
    loc("#delete").click()
    submit()
    add_person("Minh T.")
    expect(loc('#roster [data-member="005"]')).to_contain_text("Minh T. · 005")
    start_expense("Một người", "30000", ["Minh T."])
    submit()
    loc(".edit-member").last.click()
    loc("#delete").click()
    expect(loc("#delete-prompt")).to_contain_text("Một người")
    loc("#submit").click()
    expect(loc("#form-error")).to_contain_text("Hãy sửa")
    loc("#cancel").click()
    delete_first()
    start_expense("Lunch", "600000", None)
    page.route("**/changes", lambda route: route.abort(), times=1)
    loc("#submit").click()
    expect(loc("#submit")).to_have_text("Thử lại")
    submit()
    second = page.context.new_page()
    second.goto(event_url)
    second.locator(".expense").first.click()
    second.locator("#amount").fill("620000")
    loc(".expense").first.click()
    loc("#amount").fill("640000")
    submit()
    second.locator("#submit").click()
    expect(second.locator("#conflict")).to_contain_text("640.000 ₫")
    expect(second.locator("#amount")).to_have_value("620000")
    second.locator("#submit").click()
    expect(second.locator("#total")).to_have_text("620.000 ₫")
    page.reload()
    expect(loc("#total")).to_have_text("620.000 ₫")
    loc("#logout").click()
    page.wait_for_url("**/sign-in")
    assert page.context.request.get(events).status == 401
    assert not errors, errors


def check_sharing(browser):
    phone = {"viewport": {"width": 360, "height": 740}, "ignore_https_errors": True}
    owner = browser.new_context(permissions=["clipboard-read", "clipboard-write"], **phone)
    first = browser.new_context(**phone)
    second = browser.new_context(**phone)
    auth = login(owner, "fixture-a")
    saved = owner.request.post(events, headers=auth, data={
        "createKey": str(uuid.uuid4()), "code": "LIV3", "title": "Đi chơi cuối tuần",
        "date": "2026-12-24"
    }).json()
    event_id = str(saved["id"])
    changes = events + "/" + event_id + "/changes"
    saved = owner.request.post(changes, headers=auth, data={
        "revision": saved["revision"], "kind": "addMember", "name": "Lan Nguyễn có tên rất dài"
    }).json()
    manage = owner.new_page()
    left, right = first.new_page(), second.new_page()
    shared = base + "/s/LIV3"
    manage.goto(base + "/events/" + event_id)
    main_url = manage.url
    expect(manage.locator("#event-state")).to_have_text("Bản nháp")
    expect(manage.locator("#event-state .ic")).to_have_count(0)
    expect(manage.locator("#add-expense")).to_be_visible()
    share = manage.get_by_role("dialog", name="Chia sẻ với bạn bè")
    switch = share.get_by_role("switch", name="Chia sẻ liên kết")
    url = share.get_by_role("textbox", name="Liên kết sự kiện")
    copy = share.get_by_role("button", name="Sao chép liên kết")
    close = share.get_by_role("button", name="Đóng")
    manage.locator("#share-event").click()
    expect(share).to_be_visible()
    expect(url).to_have_value(shared)
    expect(url).not_to_be_editable()
    expect(switch).to_have_attribute("aria-checked", "false")
    copy.click()
    assert manage.evaluate("navigator.clipboard.readText()") == shared
    switch.click()
    expect(manage.locator("#sharing-error")).to_have_text("Thêm ít nhất một khoản chi để xuất bản.")
    expect(switch).to_have_attribute("aria-checked", "false")
    assert left.goto(shared).status == 404
    close.click()
    response = owner.request.post(changes, headers=auth, data={
        "revision": saved["revision"], "kind": "addExpense", "label": "Ăn trưa",
        "amount": 600000, "participantIds": [m["id"] for m in saved["bill"]["members"]]
    })
    assert response.ok
    manage.locator("#open-preview").click()
    preview = manage.get_by_role("dialog", name="Xem như bạn bè")
    expect(preview.locator(".friend-card")).to_be_visible()
    preview.get_by_role("button", name="Đóng").click()
    manage.locator("#share-event").click()
    expect(manage.locator("#sharing-disclosure")).to_contain_text("đoán được mã sự kiện")
    assert left.goto(shared).status == 404
    expect(copy).to_be_disabled()
    switch.press("Space")
    expect(manage.locator("#sharing-error")).to_have_text("Xác minh tài khoản nhận tiền đang chọn trước khi bật chia sẻ.")
    manage.locator("#sharing-qr-setup").click()
    expect(manage.locator("#receiving-summary")).to_be_visible()
    manage.locator("#receiving-close").click()
    configure_test_qr(owner.request, auth)
    manage.locator("#share-event").click()
    switch.press("Space")
    expect(switch).to_have_attribute("aria-checked", "true")
    expect(share).to_be_visible()
    expect(url).to_have_value(shared)
    assert share.get_by_role("button").count() == 2
    assert not share.get_by_text("Xuất bản", exact=True).count()
    expect(manage.locator("#metadata")).to_contain_text("Đang chia sẻ")
    expect(manage.locator("#event-state")).to_have_class("event-badge ongoing")
    assert manage.locator("#event-state").evaluate("node => getComputedStyle(node, '::before').width") == "7px"
    expect(manage.locator("#add-expense")).to_be_visible()
    assert manage.url == main_url
    copy.click()
    expect(manage.locator("#sharing-note")).to_have_text("Đã sao chép liên kết.")
    assert manage.evaluate("navigator.clipboard.readText()") == shared
    close.click()
    for viewer in (left, right):
        assert viewer.goto(shared).status == 200
        expect(viewer.locator(".friend-count")).to_have_text("1 người cần thanh toán")
        row = viewer.locator(".friend-row.due summary")
        row.focus()
        row.press("Enter")
        expect(viewer.locator(".friend-row.due .detail")).to_contain_text("600.000 ₫")
        assert viewer.evaluate("document.documentElement.scrollWidth === innerWidth")
    manage.locator("#edit-details").click()
    assert manage.locator("#code").evaluate("input => input.readOnly")
    manage.locator("#cancel").click()
    manage.locator(".expense").click()
    manage.locator("#amount").fill("640000")
    manage.locator("#submit").click()
    expect(manage.locator("#correction-preview")).to_contain_text("640.000 ₫")
    for viewer in (left, right):
        expect(viewer.locator(".friend-row.due .detail")).to_contain_text("600.000 ₫")
    manage.locator("#correction-back").click()
    expect(manage.locator("#amount")).to_have_value("640000")
    manage.locator("#submit").click()
    expect(manage.locator("#correction-preview")).to_be_focused()
    manage.locator("#submit").click()
    expect(manage.locator("#save-status")).to_have_text("Đã lưu")
    for viewer in (left, right):
        expect(viewer.locator(".friend-row.due .detail")).to_contain_text("640.000 ₫")
    manage.locator("#share-event").click()
    switch.press("Space")
    expect(switch).to_have_attribute("aria-checked", "false")
    expect(share).to_be_visible()
    expect(url).to_have_value(shared)
    copy.click()
    expect(manage.locator("#sharing-note")).to_have_text("Đã sao chép liên kết.")
    assert manage.evaluate("navigator.clipboard.readText()") == shared
    for viewer in (left, right):
        expect(viewer.locator("#shared-notice")).to_have_text("Không tìm thấy sự kiện")
        assert viewer.locator(".friend-row").count() == 0
        assert viewer.reload().status == 404
    expect(manage.locator("#metadata")).to_contain_text("Đã tắt chia sẻ")
    close.click()
    manage.locator("#add-expense").click()
    manage.locator("#label").fill("Kem")
    manage.locator("#amount").fill("80000")
    manage.locator("#submit").click()
    expect(manage.locator("#correction-preview")).to_contain_text("chế độ riêng tư")
    manage.locator("#submit").click()
    expect(manage.locator("#total")).to_have_text("720.000 ₫")
    manage.locator("#share-event").click()
    expect(switch).to_have_attribute("aria-checked", "false")
    expect(manage.locator("#sharing-disclosure")).to_contain_text("Liên kết cũ sẽ hoạt động trở lại")
    switch.click()
    expect(switch).to_have_attribute("aria-checked", "true")
    expect(share).to_be_visible()
    expect(url).to_have_value(shared)
    expect(manage.locator("#metadata")).to_contain_text("Đang chia sẻ")
    close.click()
    assert manage.url == main_url
    assert manage.evaluate("document.documentElement.scrollWidth === innerWidth")
    for viewer in (left, right):
        assert viewer.goto(shared).status == 200
        expect(viewer.locator(".friend-row.due summary")).to_contain_text("360.000 ₫")
    manage.locator("#roster .friend-row.due summary").press("Enter")
    manage.get_by_role("button", name="Xác nhận đã thanh toán").click()
    expect(manage.locator("#payment-summary")).to_contain_text("360.000 ₫")
    manage.locator("#payment-submit").click()
    expect(manage.locator("#payment-error")).to_have_text("Cần nhập lý do xác nhận.")
    expect(manage.locator("#payment-reason")).to_be_focused()
    manage.locator("#payment-method").select_option("verified_bank")
    manage.locator("#payment-time").fill("2026-12-24T19:30")
    manage.locator("#payment-reference").fill("001845")
    manage.locator("#payment-reason").fill("Đã đối chiếu sao kê")
    manage.locator("#payment-submit").click()
    expect(manage.locator("#save-status")).to_have_text("Đã ghi nhận thanh toán.")
    expect(manage.locator("#collect")).to_have_text("0 ₫")
    for viewer in (left, right):
        expect(viewer.locator(".friend-row.paid")).to_contain_text("Đã thanh toán")
        expect(viewer.locator(".friend-event-status")).to_have_text("Đã hoàn tất")
        assert viewer.get_by_text("001845").count() == 0
    # The last payment completes the event. Reopen it before correcting the expense.
    expect(manage.locator("#event-lifecycle")).to_have_text("Mở lại sự kiện")
    manage.locator("#event-lifecycle").click()
    manage.locator("#lifecycle-confirm").click()
    for viewer in (left, right):
        expect(viewer.locator(".friend-event-status")).to_have_text("Đang diễn ra")
    manage.locator(".expense").first.click()
    manage.locator("#amount").fill("600000")
    manage.locator("#submit").click()
    expect(manage.locator("#correction-preview")).to_contain_text("Cần hoàn lại 20.000 ₫")
    manage.locator("#submit").click()
    for viewer in (left, right):
        expect(viewer.locator(".friend-row.refund_due")).to_contain_text("20.000 ₫")
        expect(viewer.locator(".friend-count")).to_contain_text("Chờ chủ nhóm hoàn tiền")
    manage.locator("#roster .friend-row.refund_due").get_by_role("button", name="Ghi nhận hoàn tiền").click()
    expect(manage.locator("#payment-summary")).to_contain_text("20.000 ₫")
    manage.locator("#payment-reason").fill("Đã hoàn tiền mặt")
    manage.route("**/payments/refunds", lambda route: route.fulfill(status=500, json={
        "errors": [{"path": "$", "code": "refund_storage_rejected"}]
    }), times=1)
    manage.locator("#payment-submit").click()
    expect(manage.locator("#payment-error")).to_contain_text("Cơ sở dữ liệu từ chối bản ghi")
    expect(manage.locator("#payment-reason")).to_have_value("Đã hoàn tiền mặt")
    for viewer in (left, right):
        expect(viewer.locator(".friend-row.refund_due")).to_contain_text("20.000 ₫")
    manage.locator("#payment-submit").click()
    expect(manage.locator("#save-status")).to_have_text("Đã ghi nhận hoàn tiền.")
    for viewer in (left, right):
        expect(viewer.locator(".friend-row.refunded")).to_contain_text("Đã hoàn tiền")
        expect(viewer.locator(".friend-event-status")).to_have_text("Đang diễn ra")
        assert viewer.get_by_text("Đã hoàn tiền mặt").count() == 0
    manage.locator("#open-payment-history").click()
    expect(manage.locator("#payment-history-entries")).to_contain_text("001845")
    manage.get_by_text("Chi tiết khoản đã thanh toán", exact=True).click()
    expect(manage.locator("#payment-history-entries details[open]")).to_contain_text("Ăn trưa")
    expect(manage.locator("#payment-history-entries details[open]")).to_contain_text("640.000 ₫")
    manage.locator("#payment-history").get_by_role("button", name="Hủy ghi nhận").click()
    manage.locator("#payment-reason").fill("Hoàn tiền được nhập nhầm")
    manage.locator("#payment-submit").click()
    expect(manage.locator("#payment-history-entries")).to_contain_text("Đã hủy ghi nhận")
    manage.locator("#payment-history").get_by_role("button", name="Hủy ghi nhận").click()
    manage.locator("#payment-reason").fill("Chọn nhầm khoản")
    manage.locator("#payment-submit").click()
    expect(manage.locator("#payment-history-entries")).to_contain_text("Đã hủy ghi nhận")
    manage.locator("#payment-history").get_by_role("button", name="Đóng").click()
    for viewer in (left, right):
        expect(viewer.locator(".friend-row.due summary")).to_contain_text("340.000 ₫")
        expect(viewer.locator(".friend-event-status")).to_have_text("Đang diễn ra")
    manage.set_viewport_size({"width": 1280, "height": 800})
    assert manage.locator(".event-members").bounding_box()["x"] < manage.locator(".event-expenses").bounding_box()["x"]
    # The owner completes the event after removing the last unpaid dues.
    saved = owner.request.get(events + "/" + event_id).json()
    for expense in saved["bill"]["expenses"]:
        command = {
            "revision": saved["revision"], "kind": "editExpense", "id": expense["id"],
            "label": expense["label"], "amount": expense["amount"],
            "participantIds": [saved["bill"]["hostId"]]
        }
        comparison = owner.request.post(changes + "/preview", headers=auth, data=command)
        assert comparison.ok
        saved = owner.request.post(changes, headers={
            **auth, "X-Correction-Preview": comparison.json()["previewToken"]
        }, data=command).json()
    manage.reload()
    manage.locator("#event-lifecycle").click()
    manage.locator("#lifecycle-confirm").click()
    expect(manage.locator("#event-state.complete .ic")).to_be_visible()
    for viewer in (left, right):
        expect(viewer.locator(".friend-event-status.complete .ic")).to_be_visible()
    for context in (owner, first, second):
        context.close()


def check_receiving(browser):
    context = browser.new_context(viewport={"width": 360, "height": 740}, ignore_https_errors=True)
    login(context, "fixture-b")
    page = context.new_page()
    page.goto(base)
    loc = page.locator
    expect(loc("#create")).to_be_visible()
    loc("#receiving-open").click()
    expect(loc("#receiving-summary")).to_be_visible()
    loc("#receiving-edit").click()
    loc("#receiving-recipient-form [name=beneficiary]").fill("NGUYỄN VĂN AN")
    loc("#receiving-recipient-form [name=accountNumber]").fill("0012345678")
    loc("#receiving-recipient-form button[type=submit], #receiving-recipient-form button.primary").click()
    expect(loc("#receiving-number")).to_have_text("•••• 5678")
    loc("#receiving-reveal").click()
    expect(loc("#receiving-number")).to_have_text("0012345678")
    page.keyboard.press("Escape")
    expect(loc("#receiving-open")).to_be_focused()
    loc("#receiving-open").click()
    expect(loc("#receiving-number")).to_have_text("•••• 5678")
    loc("#receiving-config").click()
    loc("#receiving-sepay-form [name=apiToken]").fill("sandbox-fixture-token")
    loc("#receiving-sepay-form select").select_option("live")
    expect(loc("#receiving-sepay-form [name=apiToken]")).to_have_value("")
    loc("#receiving-sepay-form .primary").click()
    expect(loc("#receiving-mode")).to_have_text("Chính thức")
    expect(loc("#receiving-number")).to_have_text("Chưa cấu hình")
    snapshot = context.request.get(base + "/api/host/receiving").json()
    snapshot.update({
        "environment": "test", "beneficiary": "NGUYỄN THỊ MINH ANH", "lastFour": "5678",
        "recipient": {"state": "failed", "reason": "name_mismatch"},
        "api": {"state": "failed", "reason": "api_forbidden"},
        "webhook": {"state": "passed", "finishedAt": "2026-12-24T11:45:00Z"}
    })
    loc("#receiving-close").click()
    page.route(base + "/api/host/receiving", lambda route: route.fulfill(json=snapshot))
    loc("#receiving-open").click()
    expect(loc("#receiving-recipient-result .receiving-detail")).to_contain_text("Số tài khoản đã khớp.")
    expect(loc("#receiving-api-result .receiving-status")).to_have_text("Cần xử lý")
    expect(loc("#receiving-webhook-result .receiving-status")).to_have_text("Đã nhận và xác thực")
    expect(loc("#receiving-webhook-result .receiving-detail")).to_be_hidden()
    expect(loc("#receiving-ready")).to_have_text("Chưa xác minh đầy đủ")
    for width in (360, 1280):
        page.set_viewport_size({"width": width, "height": 740})
        assert loc("#receiving").evaluate("(dialog) => dialog.scrollWidth <= dialog.clientWidth")
    context.close()


def check_qr_download(page, amount, reference, crc):
    with page.expect_download() as captured:
        page.get_by_role("button", name="Lưu ảnh").click()
    assert captured.value.suggested_filename == "campuchia-thu-nghiem.png"
    assert captured.value.path().read_bytes().startswith(b"\x89PNG\r\n\x1a\n")
    if args.decode_qr:
        from PIL import Image
        import zxingcpp
        with Image.open(captured.value.path()) as png:
            decoded = zxingcpp.read_barcode(png)
            assert decoded and decoded.text == (
                "00020101021238540010A00000072701240006970423011000123456780208QRIBFTTA"
                f"53037045406{amount}5802VN62160812{reference}6304{crc}"
            )


def configure_test_qr(api, auth):
    settings = base + "/api/host/receiving"
    state = api.post(settings + "/recipient", headers=auth, data={
        "revision": 0, "environment": "test", "accountNumber": "0012345678", "beneficiary": "NGUYỄN VĂN AN"
    }).json()
    state = api.post(settings + "/sepay", headers=auth, data={
        "revision": state["revision"], "environment": "test",
        "apiToken": "fixture-bearer", "webhookSecret": "fixture-hmac"
    }).json()
    check = {"revision": state["revision"], "environment": "test"}
    assert api.post(settings + "/checks/recipient", headers=auth, data=check).ok
    pending = api.post(settings + "/checks/sepay", headers=auth, data=check).json()
    body = json.dumps({"id": 12345, "gateway": "TPBank", "accountNumber": "0012345678", "transferType": "in",
                       "transferAmount": 1000, "content": pending["webhook"]["code"]})
    timestamp = str(int(time.time()))
    signature = hmac.new(b"fixture-hmac", (timestamp + "." + body).encode(), hashlib.sha256).hexdigest()
    assert api.post(base + "/api/webhooks/sepay/test", data=body, headers={
        "Content-Type": "application/json", "X-SePay-Timestamp": timestamp, "X-SePay-Signature": "sha256=" + signature
    }).ok
    assert api.get(settings).json()["verified"]


def check_payment_qr(browser):
    owner = browser.new_context(ignore_https_errors=True)
    auth = login(owner, "fixture-a")
    api = owner.request
    configure_test_qr(api, auth)

    draft = api.post(events, headers=auth, data={
        "createKey": str(uuid.uuid4()), "code": "TAP1", "title": "Chuyến đi", "date": "2026-12-24"
    }).json()
    path = events + "/" + str(draft["id"])
    for name in ("Lan", "Minh"):
        draft = api.post(path + "/changes", headers=auth, data={
            "revision": draft["revision"], "kind": "addMember", "name": name
        }).json()
    ids = [member["id"] for member in draft["bill"]["members"]]
    draft = api.post(path + "/changes", headers=auth, data={
        "revision": draft["revision"], "kind": "addExpense", "label": "Bữa trưa", "amount": 930000, "participantIds": ids
    }).json()
    assert api.post(path + "/sharing", headers=auth, data={"from": "draft", "to": "on"}).ok

    manage = owner.new_page()
    assert manage.goto(base + "/events/" + str(draft["id"])).ok
    manage.locator("#open-preview").click()
    manage.get_by_role("button", name="Mã QR · Minh · 002").click()
    expect(manage.locator(".payment-qr")).to_contain_text("CPCTAP100201")
    image = manage.locator(".payment-qr img").element_handle()
    calls = []
    manage.on("request", lambda request: calls.append(request.url))
    manage.wait_for_timeout(10500)
    assert image.evaluate("(img) => img.isConnected")
    assert not any("/qr/" in url for url in calls), calls
    assert 2 <= calls.count(base + "/api/shared/TAP1") <= 3, calls
    manage.keyboard.press("Escape")
    expect(manage.locator(".payment-qr")).to_be_hidden()
    expect(manage.get_by_role("button", name="Mã QR · Minh · 002")).to_be_focused()
    manage.keyboard.press("Escape")

    contexts = [
        browser.new_context(ignore_https_errors=True, viewport={"width": 360, "height": 740}),
        browser.new_context(ignore_https_errors=True, viewport={"width": 360, "height": 440},
                            is_mobile=True, has_touch=True),
    ]
    pages = [context.new_page() for context in contexts]
    for page in pages:
        assert page.goto(base + "/s/TAP1").ok
        lan = page.locator('[data-member="001"]')
        expect(lan.locator(".friend-reference")).to_be_hidden()
        lan.locator("summary").first.click()
        expect(lan.locator(".friend-reference")).to_have_text("CPCTAP100101")
        expect(page.locator(".friend-status svg")).to_have_count(0)
        expect(page.locator(".friend-heading h1 + .friend-event-status")).to_be_visible()
        page.get_by_role("button", name="Mã QR · Lan · 001").click()
        expect(page.locator(".payment-qr img")).to_be_visible()
        expect(page.locator(".payment-qr h2")).to_have_text("Thanh toán cho Lan")
        expect(page.locator(".payment-qr")).to_contain_text("CPCTAP100101")
        expect(page.locator(".payment-qr [role=status]")).to_have_text(
            "Đang chờ ngân hàng xác nhận. Giữ nguyên số tiền và nội dung chuyển khoản."
        )
        expect(page.locator(".qr-fields.breakdown")).to_contain_text("0012345678")
        for label in ("Lưu ảnh", "Kiểm tra trạng thái"):
            expect(page.get_by_role("button", name=label).locator("svg")).to_be_visible()
        assert page.locator(".friend-event-status").evaluate(
            "(badge) => ['color', 'backgroundColor', 'fontWeight', 'fontSize'].map(key => getComputedStyle(badge)[key])"
        ) == manage.locator("#event-state").evaluate(
            "(badge) => ['color', 'backgroundColor', 'fontWeight', 'fontSize'].map(key => getComputedStyle(badge)[key])"
        )
        expect(page.locator(".qr-header").get_by_role("button", name="Đóng")).to_be_visible()
        expect(page.locator(".qr-footer").get_by_role("button", name="Đóng")).to_have_count(0)
        assert page.locator(".payment-qr").evaluate("(dialog) => dialog.scrollWidth <= dialog.clientWidth")
    mobile = pages[1]
    track = mobile.locator(".qr-scroll-track")
    thumb = track.locator("div")
    footer = mobile.locator(".qr-footer")
    expect(track).to_be_visible()
    expect(footer).not_to_be_in_viewport()
    start = thumb.evaluate("(thumb) => thumb.style.transform")
    mobile.locator(".qr-scroll").evaluate("(pane) => pane.scrollTop = pane.scrollHeight")
    expect(footer).to_be_in_viewport()
    expect(thumb).not_to_have_attribute("style", re.compile(re.escape(start)))
    expect(mobile.locator(".qr-save-hint")).to_be_visible()
    image_url = mobile.locator(".payment-qr img").get_attribute("src")
    requests = []
    mobile.on("request", lambda request: requests.append(request.url))
    with mobile.expect_download(timeout=5000) as captured:
        mobile.get_by_role("button", name="Lưu ảnh").tap()
    assert captured.value.url == image_url and image_url.startswith("blob:")
    assert not any("/qr/" in url for url in requests), requests
    assert captured.value.suggested_filename == "campuchia-thu-nghiem.png"
    assert captured.value.path().read_bytes().startswith(b"\x89PNG\r\n\x1a\n")
    mobile.set_viewport_size({"width": 360, "height": 1000})
    expect(track).to_be_hidden()

    first = pages[0]
    first.get_by_role("button", name="Kiểm tra trạng thái").click()
    expect(first.locator(".payment-qr [role=status]")).to_have_text(
        "Chưa nhận được xác nhận. Nếu bạn đã chuyển khoản, vui lòng không chuyển lại. Hãy liên hệ người tạo nhóm."
    )
    expect(first.locator(".payment-qr [role=status] strong")).to_have_text(
        "Nếu bạn đã chuyển khoản, vui lòng không chuyển lại."
    )
    check_qr_download(first, 310000, "CPCTAP100101", "ED89")
    code = "CPCTAP100101"
    timestamp = str(int(time.time()))
    body = json.dumps({
        "id": 81001, "gateway": "TPBank", "accountNumber": "0012345678", "transferType": "in",
        "transferAmount": 310000, "code": code, "content": code,
        "transactionDate": datetime.now(timezone(timedelta(hours=7))).strftime("%Y-%m-%d %H:%M:%S")
    })
    signature = hmac.new(b"fixture-hmac", (timestamp + "." + body).encode(), hashlib.sha256).hexdigest()
    confirmation = api.post(base + "/api/webhooks/sepay/test", data=body, headers={
        "Content-Type": "application/json", "X-SePay-Timestamp": timestamp, "X-SePay-Signature": "sha256=" + signature
    })
    assert confirmation.ok, confirmation.text()
    expect(manage.locator("#collect")).to_have_text("310.000 ₫", timeout=10000)
    for page in pages:
        expect(page.locator(".payment-qr img")).to_have_count(0)
        expect(page.locator(".payment-qr [role=status]")).to_have_text("✓ Đã thanh toán")
        expect(page.get_by_role("button", name="Mã QR · Lan · 001")).to_have_count(0)
        expect(page.locator(".paid .friend-reference")).to_have_text("CPCTAP100101")
        page.get_by_role("button", name="Đóng", exact=True).click()
        page.get_by_role("button", name="Mã QR · Minh · 002").click()
        expect(page.locator(".payment-qr")).to_contain_text("CPCTAP100201")
    check_qr_download(first, 310000, "CPCTAP100201", "350B")
    old_key = first.request.get(base + "/api/shared/TAP1").json()["members"][2]["qrKey"]
    current = api.get(path).json()
    change = {"revision": current["revision"], "kind": "addExpense", "label": "Nước", "amount": 20000,
              "participantIds": [ids[2]]}
    preview = api.post(path + "/changes/preview", headers=auth, data=change).json()
    assert api.post(path + "/changes", headers={**auth, "X-Correction-Preview": preview["previewToken"]}, data=change).ok
    stale = first.request.post(base + "/api/shared/TAP1/members/002/qr/download", form={"qrKey": old_key})
    assert stale.status == 409
    for page in pages:
        expect(page.locator(".payment-qr img")).to_have_count(0)
        expect(page.locator(".payment-qr [role=status]")).to_contain_text("330.000")
        page.get_by_role("button", name="Xem mã QR mới").click()
        expect(page.locator(".payment-qr")).to_contain_text("CPCTAP100202")
    check_qr_download(first, 330000, "CPCTAP100202", "15B3")
    contexts[0].set_offline(True)
    expect(first.locator(".payment-qr img")).to_have_count(0)
    expect(first.get_by_role("button", name="Lưu ảnh")).to_have_count(0)
    contexts[0].set_offline(False)
    expect(first.locator(".payment-qr")).to_contain_text("CPCTAP100202")
    assert api.post(path + "/sharing", headers=auth, data={"from": "on", "to": "off"}).ok
    for page in pages:
        expect(page.locator(".payment-qr img")).to_have_count(0)
        expect(page.locator(".payment-qr [role=status]")).to_have_text("Không tìm thấy sự kiện")
    for context in contexts:
        context.close()
    owner.close()


with sync_playwright() as pw:
    browser = pw.chromium.launch(channel=args.channel)
    if args.qr_only:
        check_payment_qr(browser)
        print("Test QR display, download, updates and automatic settlement passed on two guest pages.")
        if args.decode_qr:
            print("ZXing decoded all three downloaded VietQR payloads.")
    else:
        check_access(browser)
        context = browser.new_context(viewport={"width": 360, "height": 740}, ignore_https_errors=True)
        run(context.new_page())
        check_sharing(browser)
        check_receiving(browser)
        print("Private events, editor checks, manual payments, live sharing and receiving settings passed.")
    browser.close()

"""Run the E01 cases with Playwright. Optional --restart exercises the named test container."""
import argparse
import subprocess
import time
import unicodedata
from urllib.request import urlopen
from urllib.error import URLError

from playwright.sync_api import expect, sync_playwright


parser = argparse.ArgumentParser()
parser.add_argument("url")
parser.add_argument("--channel", default="msedge")
parser.add_argument("--restart", metavar="CONTAINER")
parser.add_argument("--idle", action="store_true")
args = parser.parse_args()
base = args.url.rstrip("/")


def run(page):
    page.set_default_timeout(5000)
    page.goto(base)
    errors = []
    posts = []
    page.on("pageerror", lambda error: errors.append(str(error)))
    page.on("request", lambda req: posts.append(req.post_data_json) if req.method == "POST" else None)
    loc = page.locator
    dialog = loc("#editor")
    expect(page.get_by_text("Dữ liệu sẽ mất khi bạn tải lại hoặc đóng trang.")).to_be_visible()

    def submit():
        with page.expect_response(lambda r: r.url.endswith("/api/bills/calculate")) as sent:
            loc("#submit").click()
        assert sent.value.status == 200
        expect(dialog).not_to_be_visible()
        return sent.value.json()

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

    # Create the host using the keyboard alone.
    page.keyboard.press("Tab")
    expect(loc("#add-member")).to_be_focused()
    assert loc("#add-member").evaluate("e => getComputedStyle(e).outlineStyle") != "none"
    page.keyboard.press("Enter")
    expect(loc("#name")).to_be_focused()
    page.keyboard.press("Enter")
    expect(loc("#name-error")).to_have_text("Nhập tên thành viên.")
    page.keyboard.insert_text("Hùng")
    page.keyboard.press("Enter")
    expect(dialog).not_to_be_visible()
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
    for index, count in [(1, 3), (3, 1)]:
        summary = loc("summary").nth(index)
        summary.focus()
        page.keyboard.press("Enter")
        expect(loc("details").nth(index).locator(".detail")).to_have_count(count)
    expect(loc("details").nth(1).locator(".detail small").last).to_have_text("Cùng chia (2): Lan, Minh")
    long_name = "Nguyễn" * 8
    add_person(long_name)
    check_totals("1.040.000", "770.000")
    expect(loc("details").nth(1)).to_have_attribute("open", "")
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
    page.route("**/api/bills/calculate", oversized, times=1)
    loc("#submit").click()
    expect(loc("#form-error")).to_contain_text("256 KiB")
    expect(loc("#amount")).to_have_value("120.000")
    check_totals("1.040.000", "770.000")
    loc("#cancel").click()
    for _ in range(3):
        delete_first()
    check_totals("0", "0")
    page.reload()
    for n in ["Hùng", "Lan", "Minh", "An"]:
        add_person(n)

    friends = ["Lan", "Minh", "An"]
    start_expense("Ăn tối", "100000", friends)
    check_preview("33.333", "1")
    before = len(posts)
    loc("#submit").evaluate("button => { button.click(); button.click(); }")
    expect(dialog).not_to_be_visible()
    assert len(posts) == before + 1
    check_totals("100.000", "99.999")
    loc("summary").first.click()
    expect(loc("details").first.locator(".detail small")).to_have_text("Cùng chia (3): Lan, Minh, An")
    expect(loc("details").first.locator(".detail")).to_contain_text("Phần lẻ người tạo nhóm chịu1 ₫")

    # Retain old totals and retry exactly the same candidate after transport failure.
    loc(".expense").click()
    expect(page.get_by_role("checkbox", name="Hùng")).not_to_be_checked()
    loc("#amount").fill("100001")
    before_restart = []
    def lose_response(route):
        before_restart.append(route.fetch().json())
        route.abort()
    page.route("**/api/bills/calculate", lose_response, times=1)
    loc("#submit").click()
    expect(loc("#submit")).to_have_text("Thử lại")
    check_totals("100.000", "99.999")
    if args.restart:
        subprocess.run(["docker", "restart", args.restart], check=True, capture_output=True)
        for attempt in range(100):
            try:
                with urlopen(base + "/healthz", timeout=1) as health:
                    if health.status == 200:
                        break
            except (URLError, OSError):
                time.sleep(.1)
        else:
            raise AssertionError("Container did not recover")
    check_preview("33.333", "2")
    assert submit() == before_restart[0]
    assert posts[-1] == posts[-2]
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
    add_person("Minh P.")
    add_person("Minh T.")
    second = page.context.new_page()
    second.goto(base)
    expect(second.locator("#member-count")).to_have_text("0")
    expect(loc("#member-count")).to_have_text("6")
    assert page.url == base + "/"
    assert page.evaluate("localStorage.length + sessionStorage.length") == 0
    assert not page.context.cookies()
    page.reload()
    expect(loc("#member-count")).to_have_text("0")
    check_totals("0", "0")
    if args.idle:
        requests = []
        page.on("request", lambda req: requests.append(req.url))
        page.wait_for_timeout(60000)
        assert not requests
    assert not errors, errors


with sync_playwright() as pw:
    browser = pw.chromium.launch(channel=args.channel)
    context = browser.new_context(viewport={"width": 360, "height": 740})
    run(context.new_page())
    browser.close()
print("Vietnamese editor cases passed.")

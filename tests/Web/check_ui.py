"""Offline UI regression checks. Run with Python 3, Playwright and Chromium.

    python tests/Web/check_ui.py [--screenshot PATH]

All requests are intercepted. No server, credentials or Exchange installation are used.
"""
import argparse
import hashlib
import json
from pathlib import Path
import shutil
import xml.etree.ElementTree as ET

from playwright.sync_api import expect, sync_playwright


ROOT = Path(__file__).resolve().parents[2]
ORIGIN = "https://mail.contoso.test:8443"
CSP = "default-src 'self'; frame-ancestors 'none'; form-action 'self'; base-uri 'none'; object-src 'none'"
SAMPLE = (ROOT / "routing-config.sample.xml").read_text(encoding="utf-8-sig")
ADMIN_SID = "S-1-5-21-1234567-1234567-1234567-1001"
LOGS = {"routing": "Routing: <relay> & mail", "audit": "Audit: <admin> & editor"}
FAKE = "fake form value"
TOKEN = "fixture-csrf"


def version(xml):
    return hashlib.sha256(xml.encode()).hexdigest()


class MockService:
    """A stateful subset of the flat JSON protocol in management/PROTOCOL.md."""

    def __init__(self, role):
        self.role = role
        self.active = SAMPLE
        self.draft = None
        self.history = {}
        self.actions = []
        self.errors = []
        self.authenticated = False
        self.routing_log = LOGS["routing"]

    def route(self, route):
        req = route.request
        try:
            assert req.url.startswith(ORIGIN + "/"), "unexpected site"
            path = req.url[len(ORIGIN) :]
            if req.method == "GET":
                static = {"/": "index.html", "/app.js": "app.js", "/style.css": "style.css"}
                assert path in static, path
                route.fulfill(path=ROOT / "web" / static[path], headers={"Content-Security-Policy": CSP})
                return
            assert path == "/api" and req.method == "POST"
            assert req.headers["content-type"].startswith("application/json")
            values = req.post_data_json
            assert all(isinstance(value, str) for value in values.values())
            action = values.pop("action")
            if action != "login":
                assert self.authenticated and req.headers["x-csrf-token"] == TOKEN
            self.actions.append(action)
            reply = self.respond(action, values)
            route.fulfill(json={"ok": True, **reply})
        except Exception as error:
            self.errors.append(repr(error))
            route.fulfill(status=400, json={"ok": False, "error": "Unexpected UI request"})

    def respond(self, action, values):
        if action == "login":
            assert values == {"user": r"CONTOSO\mailops", "password": FAKE}
            self.authenticated = True
            return dict(csrf=TOKEN, user=values["user"], role=self.role)
        if action == "logout":
            self.authenticated = False
            return {}
        if action == "read":
            return dict(xml=self.active, version=version(self.active))
        if action == "logs":
            kind = values["kind"]
            return dict(text=self.routing_log if kind == "routing" else LOGS[kind])
        if action == "test":
            first = ET.fromstring(values["xml"]).find("routingRules/rule")
            assert values["envelope"] == "ops@contoso.com"
            assert values["recipients"] == "partner@outside.test, internal@contoso.com"
            assert first.get("senderAddress") == values["envelope"]
            assert first.get("recipientDomain") == "@outside.test"
            return dict(result=json.dumps(dict(
                From=first.get("sendAsAlias"), Envelope=None,
                Routes=[dict(Rule=0, Local=False, AddressSpace=first.get("addressSpace")),
                        dict(Rule=-1, Local=True, AddressSpace=None)])))
        assert self.role != "Reader", action
        revision = version(self.draft) if self.draft else ""
        if action == "draft":
            return dict(xml=self.draft or self.active, version=version(self.active), revision=revision)
        if action in ("save", "publish", "rollback"):
            assert values["version"] == version(self.active)
            if action != "rollback":
                assert values["revision"] == revision
            if action == "save":
                self.draft = values["xml"]
                ET.fromstring(self.draft)
                return dict(revision=version(self.draft))
            if action == "publish":
                assert revision and "xml" not in values
                self.history["20261201-140000000-" + "a" * 32] = self.active
                self.active, self.draft = self.draft, None
            else:
                self.active = self.history[values["target"]]
            return dict(version=version(self.active))
        if action == "history":
            return dict(versions=list(self.history))
        assert self.role == "Administrator", action
        if action == "clear":
            self.routing_log = ""
        elif action == "roles":
            return dict(roles={ADMIN_SID: "Administrator"})
        elif action in ("connector", "restart"):
            assert values.pop("password") == FAKE
            if action == "connector":
                assert values == dict(host="smtp.example.test", addressSpace="route-relay.local", port="25")
            else:
                assert values == {}
        elif action == "grant":
            assert values == {"account": r"CONTOSO\readers", "role": "Reader"}
            self.authenticated = False
        else:
            raise AssertionError(action)
        return {}


def control(page, action):
    return page.locator(f'button[data-do="{action}"]')


def tab(page, name):
    page.locator(f'nav [data-i="{name}"]').click()
    expect(page.locator("body")).not_to_have_attribute("aria-busy", "true")


def check_width(page):
    assert page.evaluate("document.documentElement.scrollWidth <= window.innerWidth"), "Layout overflow"


def login(page):
    page.goto(ORIGIN)
    expect(page.locator("h1")).to_have_text("Вход в управление")
    check_width(page)
    page.locator('#login [name="user"]').fill(r"CONTOSO\mailops")
    page.locator('#login [name="password"]').fill(FAKE)
    page.locator("#login button").click()
    expect(page.locator("tbody tr")).to_have_count(32)
    check_width(page)


def check_logs(page, admin=False):
    tab(page, "logs")
    expect(page.locator("pre.log")).to_have_text(LOGS["routing"])
    expect(control(page, "clear")).to_have_count(1 if admin else 0)
    control(page, "audit").click()
    expect(page.locator("pre.log")).to_have_text(LOGS["audit"])
    expect(page.locator("pre.log admin")).to_have_count(0)
    expect(control(page, "clear")).to_have_count(0)
    check_width(page)
    control(page, "routing").click()
    expect(page.locator("pre.log")).to_have_text(LOGS["routing"])


def check_reader(page, mock):
    expect(page.locator("footer")).to_contain_text("Читатель")
    expect(page.locator("nav button")).to_have_count(3)
    for name in ("save", "publish", "edit", "up", "down"):
        expect(control(page, name)).to_have_count(0)
    check_logs(page)
    control(page, "lang").click()
    expect(page.locator("h1")).to_have_text("Logs")
    expect(page.locator("html")).to_have_attribute("lang", "en")
    expect(page.locator("footer")).to_contain_text("Reader")
    tab(page, "rules")
    page.locator("#filter").fill("CEO-to-VIP")
    expect(page.locator("tbody tr")).to_have_count(1)
    control(page, "logout").click()
    expect(page.locator("h1")).to_have_text("Sign in")
    assert set(mock.actions) == {"login", "read", "logs", "logout"}


def check_editor(page, mock):
    expect(page.locator("footer")).to_contain_text("Редактор")
    expect(page.locator("nav button")).to_have_count(4)
    check_logs(page)
    tab(page, "rules")
    control(page, "lang").click()
    rows = page.locator("tbody tr")
    control(rows.nth(1), "edit").click()
    page.locator('#rule [name="name"]').fill("Ops & Partners")
    page.locator('#rule [name="senderAddress"]').fill("ops@contoso.com")
    page.locator('#rule [name="recipientDomain"]').fill("@outside.test")
    page.locator('#rule [name="sendAsAlias"]').fill("ops@alias.test")
    page.locator("#rule .primary").click()
    expect(rows.nth(1)).to_contain_text("Ops & Partners")
    control(rows.nth(1), "up").click()
    expect(rows.first).to_contain_text("Ops & Partners")
    expect(control(page, "publish")).to_be_disabled()
    tab(page, "test")
    page.locator('#test [name="envelope"]').fill("ops@contoso.com")
    page.locator('#test [name="recipients"]').fill("partner@outside.test, internal@contoso.com")
    page.locator("#test button").click()
    for part in ("Ops & Partners", "ops@alias.test", "Local"):
        expect(page.locator("#result")).to_contain_text(part)
    assert mock.active == SAMPLE and mock.draft is None
    control(page, "save").click()
    expect(control(page, "publish")).to_be_enabled()
    assert mock.active == SAMPLE and mock.draft
    control(page, "publish").click()
    expect(page.locator("#publish pre")).to_contain_text("Ops & Partners")
    assert "publish" not in mock.actions
    page.locator("#publish .primary").click()
    expect(page.locator("#notice")).to_have_text("Rules published")
    assert ET.fromstring(mock.active).find("routingRules/rule").get("name") == "Ops & Partners"
    tab(page, "history")
    expect(page.locator("#view")).to_contain_text("only rules and aliases")
    page.once("dialog", lambda confirm: confirm.accept())
    control(page, "rollback").click()
    expect(rows.first).to_contain_text("CEO-to-VIP-Client")
    assert mock.active == SAMPLE


def check_admin(page, mock, screenshot):
    expect(page.locator("nav button")).to_have_count(7)
    if screenshot:
        page.screenshot(path=screenshot)
    check_logs(page, admin=True)
    page.once("dialog", lambda confirm: confirm.accept())
    control(page, "clear").click()
    expect(page.locator("pre.log")).to_have_text("Журнал пуст.")
    tab(page, "settings")
    page.locator('#settings [name="domains"]').fill("new.example")
    page.locator('#settings [name="logLevel"]').select_option("Warning")
    page.locator("#settings button").click()
    control(page, "save").click()
    expect(control(page, "publish")).to_be_enabled()
    staged = ET.fromstring(mock.draft)
    assert staged.findtext("localDomains/domain") == "new.example"
    assert staged.findtext("logging/logLevel") == "Warning"
    tab(page, "exchange")
    page.locator('#connector [name="host"]').fill("smtp.example.test")
    page.locator('#connector [name="addressSpace"]').fill("route-relay.local")
    page.locator("#connector button").click()
    for action in ("connector", "restart"):
        if action == "restart":
            control(page, action).click()
        modal = page.locator("#confirm-" + action)
        expect(modal).to_be_visible()
        assert action not in mock.actions
        modal.locator("input[type=password]").fill(FAKE)
        modal.locator("button.primary").click()
        expect(modal).to_be_hidden()
        assert mock.actions[-1] == action
    tab(page, "access")
    expect(page.locator("code")).to_have_text(ADMIN_SID)
    expect(control(page, "revoke")).to_be_visible()
    page.locator('#grant [name="account"]').fill(r"CONTOSO\readers")
    page.once("dialog", lambda confirm: confirm.accept())
    page.locator("#grant button").click()
    expect(page.locator("#login")).to_be_visible()
    assert mock.actions[-1] == "grant"


def main(screenshot):
    with sync_playwright() as pw:
        browser = pw.chromium.launch(headless=True, executable_path=shutil.which("chromium"),
                                     args=["--disable-background-networking"])
        try:
            for role, width in [("Reader", 390), ("Editor", 1280), ("Administrator", 1512)]:
                mock = MockService(role)
                context = browser.new_context(locale="ru-RU", viewport={"width": width, "height": 900},
                                              service_workers="block")
                context.route("**/*", mock.route)
                page = context.new_page()
                page.set_default_timeout(5000)
                page.on("pageerror", lambda error: mock.errors.append(str(error)))
                page.on("console", lambda msg: mock.errors.append(msg.text) if msg.type == "error" else None)
                try:
                    login(page)
                    if role == "Reader":
                        check_reader(page, mock)
                    elif role == "Editor":
                        check_editor(page, mock)
                    else:
                        check_admin(page, mock, screenshot)
                    assert not mock.errors, mock.errors
                    print(f"PASS: {role}, width={width}, {len(mock.actions)} mock API actions")
                finally:
                    if mock.errors:
                        print("Errors:", mock.errors)
                    context.close()
        finally:
            browser.close()


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--screenshot", type=Path)
    main(parser.parse_args().screenshot)

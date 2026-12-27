import http.server
import os
import sys
import threading
import time

from PyQt5.QtCore import Qt, QUrl, QTimer, QEventLoop
from PyQt5.QtWidgets import QApplication

QApplication.setAttribute(Qt.AA_ShareOpenGLContexts, True)
HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
import multibrowser as mb

TMP = os.path.join(os.environ.get("TEMP", "."), "mb_review")
os.makedirs(TMP, exist_ok=True)
PROFILE = os.path.join(TMP, "profile2")
LOG = open(os.path.join(TMP, "review2.log"), "w", encoding="utf-8")
R = []


def p(*a):
    LOG.write(" ".join(str(x) for x in a) + "\n")
    LOG.flush()


def check(name, cond, extra=""):
    R.append(bool(cond))
    p(("PASS " if cond else "FAIL ") + name + (" :: " + str(extra) if extra != "" else ""))


def settle(view, ms=8000):
    loop = QEventLoop()
    view.loadFinished.connect(lambda ok: QTimer.singleShot(250, loop.quit))
    QTimer.singleShot(ms, loop.quit)
    loop.exec_()


def spin(ms):
    loop = QEventLoop()
    QTimer.singleShot(ms, loop.quit)
    loop.exec_()


PAGE = b"""<!doctype html><meta charset=utf-8><title>Review Page</title>
<h1>Review</h1>
<a id=lnk href="/page2.html">link</a>
<button id=pop onclick="window.open('/page2.html')">popup</button>
<button id="dl" onclick="var a=document.createElement('a');a.href='/file.bin';a.download='file.bin';document.body.appendChild(a);a.click()">dl</button>"""
PAGE2 = b"""<!doctype html><meta charset=utf-8><title>Second</title><h1>Second</h1>"""
BIG = b"x" * (2 * 1024 * 1024)


class H(http.server.BaseHTTPRequestHandler):
    def log_message(self, *a):
        pass

    def do_GET(self):
        m = {"/page.html": (PAGE, "text/html; charset=utf-8"),
             "/page2.html": (PAGE2, "text/html; charset=utf-8"),
             "/file.bin": (BIG, "application/octet-stream")}
        if self.path not in m:
            self.send_response(404)
            self.end_headers()
            return
        body, ct = m[self.path]
        self.send_response(200)
        self.send_header("Content-Type", ct)
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)


srv = http.server.HTTPServer(("127.0.0.1", 0), H)
PORT = srv.server_address[1]
threading.Thread(target=srv.serve_forever, daemon=True).start()
BASE = f"http://127.0.0.1:{PORT}"
p("BASE", BASE)

app = QApplication(sys.argv)
app.setStyle("Fusion")
win = mb.BrowserWindow(QUrl("about:blank"), base_dir=PROFILE)
win.store.path = os.path.join(PROFILE, "profile.json")
win.store.data = {"history": [], "bookmarks": [],
                  "settings": {"home": "about:blank", "vertical_tabs": True,
                               "restore_session": False, "adblock": True,
                               "suggestions": True, "last_urls": []}, "zoom": {}}
win.store.save()
win.show()
spin(500)

# ===== 1. навигация по ссылке в той же вкладке =====
tab = win.current_tab()
n_before = win.tabs.count()
tab.view.setUrl(QUrl(BASE + "/page.html"))
settle(tab.view)
check("страница загружена", tab.view.url().path() == "/page.html", tab.view.url().toString())
win.store.data["history"] = []

# клик по ссылке через JS (легче, чем координатный ввод)
tab.view.page().runJavaScript("document.getElementById('lnk').click()")
settle(tab.view)
spin(400)
check("клик по ссылке открывает ту же вкладку",
      tab.view.url().path() == "/page2.html" and win.tabs.count() == n_before,
      f"{tab.view.url().path()} tabs={win.tabs.count()}")
check("заголовок вкладки обновился", win.tabs.tabText(0).startswith("Second"),
      win.tabs.tabText(0))

# ===== 2. история: сколько записей на один визит =====
urls = [h["url"] for h in win.store.data["history"]]
p("HIST", urls)
check("история: ровно одна запись на страницу", urls.count(BASE + "/page.html") == 1
      and urls.count(BASE + "/page2.html") == 1,
      f"page={urls.count(BASE + '/page.html')} page2={urls.count(BASE + '/page2.html')}")
check("история: заголовки не пустые", all(h["title"] for h in win.store.data["history"]),
      [h["title"] for h in win.store.data["history"]])

# ===== 3. window.open -> новая вкладка =====
win.navigate(QUrl(BASE + "/page.html"))
settle(win.current_tab().view)
spin(300)
n0 = win.tabs.count()
win.current_tab().view.page().runJavaScript("document.getElementById('pop').click()")
spin(2500)
check("window.open создаёт новую вкладку", win.tabs.count() == n0 + 1,
      f"{n0}->{win.tabs.count()}")
if win.tabs.count() > n0:
    pop_tab = win.tabs.widget(win.tabs.count() - 1)
    check("popup загрузил URL", pop_tab.view.url().path() == "/page2.html",
          pop_tab.view.url().toString())

# ===== 4. зум =====
t = win.current_tab()
win.zoom(0.1)
check("зум +10%", abs(t.view.zoomFactor() - 1.1) < 1e-6, t.view.zoomFactor())
win.zoom(0)
check("сброс зума", abs(t.view.zoomFactor() - 1.0) < 1e-6, t.view.zoomFactor())

# ===== 5. закладки =====
win.store.toggle_bookmark("T", BASE + "/page.html")
win.refresh_bookmarks()
check("закладка добавлена", win.store.is_bookmarked(BASE + "/page.html"))

# ===== 6. адаптив/метрики панелей =====
win.resize(1280, 800)
spin(300)
check("вертикальные вкладки ширина 190-340",
      190 <= win.vert_tabs.width() <= 340, win.vert_tabs.width())
check("бо��овая панель ширина 230-360",
      230 <= win.side_stack.width() <= 360, win.side_stack.width())
check("область контента > 400px", win.tabs.width() > 400, win.tabs.width())

# ===== 7. снимок окна =====
shot = os.path.join(TMP, "review_windows.png")
ok = win.save_screenshot(shot)
check("снимок окна сохранён", ok and os.path.getsize(shot) > 10000,
      os.path.getsize(shot) if os.path.exists(shot) else 0)

# ===== 8. блокировщик: реальная проверка =====
class Probe(mb.Interceptor):
    def interceptRequest(self, info):
        super().interceptRequest(info)
        probe_hits.append(info.requestUrl().toString())


probe_hits = []
inter = win.interceptor
blocked_before = inter.blocked

import PyQt5.QtCore as qc


class FakeUrl:
    def __init__(self, s):
        self._u = QUrl(s)

    def host(self):
        return self._u.host()


class FakeInfo:
    def __init__(self, url):
        self.url = url
        self.blocked = False

    def requestUrl(self):
        return FakeUrl(self.url)

    def block(self, b):
        self.blocked = b


for u, expect in [("https://ads.doubleclick.net/x", True),
                  ("https://mc.yandex.ru/metrika", True),
                  ("https://example.com/a", False),
                  ("https://notdoubleclick.net/a", False)]:
    fi = FakeInfo(u)
    inter.interceptRequest(fi)
    check(f"блокировка {u}", fi.blocked == expect, fi.blocked)

# ===== 9. профиль: истории хранится 800, но лимит в настройках не применяется =====
win.store.data["history"] = [{"title": "x", "url": f"https://h{i}.example/",
                              "time": "2026-11-26T10:00:00"} for i in range(1200)]
win.store.settings["history_limit"] = 50
win.store.save()
check("лимит истории из настроек соблюдается при сохранении",
      len(win.store.data["history"]) <= 50, len(win.store.data["history"]))

# ===== 10. bit of safety: javascript: URL =====
u = win.normalize_input("javascript:alert(document.cookie)")
check("javascript: при вводе в адресную строку исполняется как URL!",
      u.scheme() == "javascript", u.toString())

# ===== 11. session restore + closeEvent =====
win.store.data["history"] = []
tab.view.setUrl(QUrl(BASE + "/page.html"))
settle(tab.view)
win.close()
spin(400)
import json
saved = json.load(open(win.store.path, encoding="utf-8"))
check("сессия сохранена при закрытии", any("/page.html" in x for x in
                                           saved["settings"].get("open_tabs", [])),
      saved["settings"].get("open_tabs"))

# ===== 12. инкогнито =====
inc = mb.BrowserWindow(QUrl(BASE + "/page.html"), incognito=True, base_dir=PROFILE)
inc.show()
spin(2500)
check("инкогнито: профиль MemoryHttpCache",
      inc.profile.httpCacheType() == inc.profile.MemoryHttpCache, inc.profile.httpCacheType())
check("инкогнито: куки не сохраняются",
      inc.profile.persistentCookiesPolicy() == inc.profile.NoPersistentCookies,
      inc.profile.persistentCookiesPolicy())
hist_before = len(inc.store.data["history"])
p("INCOG_HIST_BEFORE", hist_before)
# перезапуск с диска: история инкогнито не должна туда попасть
saved2 = json.load(open(inc.store.path, encoding="utf-8"))
leak = [h for h in saved2["history"] if "/page.html" in h["url"]]
p("INCOG_LEAK_IN_FILE", leak)
check("инкогнито не пишет историю в файл", len(leak) == 0, leak)
inc.close()

# ===== 13. новое окно: свой store =====
w2 = mb.BrowserWindow(QUrl("about:blank"), base_dir=PROFILE)
p("WINDOW2 store same path", w2.store.path == win.store.path)
w2.close()

# ===== 14. многократное открытие/закрытие вкладок (утечка) =====
w3 = mb.BrowserWindow(QUrl("about:blank"), base_dir=PROFILE)
w3.show()
spin(400)
t0 = time.time()
for i in range(8):
    w3.new_tab(QUrl("about:blank"), background=True)
for i in range(w3.tabs.count()):
    pass
while w3.tabs.count() > 1:
    w3.close_tab(w3.tabs.count() - 1)
spin(400)
check("создание/закрытие 8 вкладок без падения", w3.tabs.count() == 1,
      f"{w3.tabs.count()} tabs, {time.time()-t0:.1f}s")
w3.close()

srv.shutdown()
p(f"TOTAL {sum(R)}/{len(R)}")
LOG.close()
sys.exit(0 if all(R) else 1)

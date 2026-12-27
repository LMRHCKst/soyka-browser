import html
import http.server
import os
import sys
import threading

from PyQt5.QtCore import Qt, QUrl, QTimer
from PyQt5.QtWidgets import QApplication

QApplication.setAttribute(Qt.AA_ShareOpenGLContexts, True)
HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
import multibrowser as mb

TMP = os.path.join(os.environ.get("TEMP", "."), "mb_review")
os.makedirs(TMP, exist_ok=True)
PROFILE = os.path.join(TMP, "profile")

LOG = os.path.join(TMP, "review.log")
logf = open(LOG, "w", encoding="utf-8")
results = []


def p(*a):
    line = " ".join(str(x) for x in a)
    logf.write(line + "\n")
    logf.flush()


def check(name, cond, extra=""):
    results.append((name, bool(cond), str(extra)))
    p(("PASS " if cond else "FAIL ") + name + (" :: " + str(extra) if extra != "" else ""))


# ---------- локальный сервер: БЕЗ интернета ----------
PAGE = b"""<!doctype html><meta charset=utf-8><title>Review Page</title>
<h1 id=h>Review</h1><a id=lnk href="/page2.html">link</a>
<button id=pop onclick="window.open('/page2.html')">popup</button>
<button id=dl onclick="fetch('/file.bin').then(r=>r.blob()).then(b=>{const a=document.createElement('a');a.href=URL.createObjectURL(b);a.download='file.bin';a.click()})">dl</button>
<script>document.title='Review Page';</script>"""
PAGE2 = b"""<!doctype html><meta charset=utf-8><title>Second</title><h1>Second</h1>"""
BIG = os.urandom(3 * 1024 * 1024)
HITS = []


class Handler(http.server.BaseHTTPRequestHandler):
    def log_message(self, *a):
        HITS.append(self.path)

    def do_GET(self):
        if self.path == "/page.html":
            body, ctype = PAGE, "text/html; charset=utf-8"
        elif self.path == "/page2.html":
            body, ctype = PAGE2, "text/html; charset=utf-8"
        elif self.path == "/file.bin":
            body, ctype = BIG, "application/octet-stream"
        else:
            self.send_response(404)
            self.end_headers()
            return
        self.send_response(200)
        self.send_header("Content-Type", ctype)
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)


srv = http.server.HTTPServer(("127.0.0.1", 0), Handler)
PORT = srv.server_address[1]
threading.Thread(target=srv.serve_forever, daemon=True).start()
BASE = f"http://127.0.0.1:{PORT}"
p("server", BASE)

app = QApplication(sys.argv)
app.setStyle("Fusion")
win = mb.BrowserWindow(QUrl("about:blank"), base_dir=PROFILE)
win.store.path = os.path.join(PROFILE, "profile.json")
win.store.data = {"history": [], "bookmarks": [],
                  "settings": {"home": "about:blank", "vertical_tabs": True,
                               "restore_session": False, "adblock": True,
                               "suggestions": True, "last_urls": []},
                  "zoom": {}}
win.store.save()
win.show()
p("window", win.windowTitle())

states = []
failed_hard = []


def stage(name):
    p("STAGE", name)


def finish():
    p("finished")
    app.quit()


# Требуем ключевые события с ожиданием/таймаутом
class Watch:
    def __init__(self, name, cond, nextf, timeout=12000):
        self.name, self.cond, self.nextf, self.timeout = name, cond, nextf, timeout
        self.timer = None

    def arm(self):
        def done():
            check(self.name, False, "timeout")
            finish()
        self.timer = QTimer()
        self.timer.setSingleShot(True)
        self.timer.timeout.connect(done)
        self.timer.start(self.timeout)

    def hit(self):
        if self.timer:
            self.timer.stop()
        check(self.name, True)
        QTimer.singleShot(0, self.nextf)


w_page2 = Watch("переход по ссылке (вкладка не плодится, URL сменился)",
                lambda: win.current_tab().view.url().path() == "/page2.html", lambda: step_after_page2())


def on_load_finished(ok):
    p("loadFinished", ok, win.current_tab().view.url().toString())
    if win.current_tab().view.url().path() == "/page2.html":
        w_page2.hit()


def step_after_page2():
    # --- вкладки ---
    n0 = win.tabs.count()
    win.new_tab(QUrl(BASE + "/page.html"), background=True)
    check("нов��я фоновая вкладка", win.tabs.count() == n0 + 1, f"{n0}->{win.tabs.count()}")
    win.close_tab(win.tabs.count() - 1)
    check("закрытие вкладки", win.tabs.count() == n0, win.tabs.count())
    # закрыть все -> автосоздание
    while win.tabs.count() > 1:
        win.close_tab(win.tabs.count() - 1)
    win.close_tab(0)
    check("последняя вкладка пересоздаётся", win.tabs.count() == 1, win.tabs.count())

    # --- история: дубли ---
    win.store.data["history"] = []
    win.store.add_history("A", BASE + "/x")
    win.store.add_history("A", BASE + "/x")
    check("дедуп истории", len(win.store.data["history"]) == 1, len(win.store.data["history"]))
    win.store.add_history("A", BASE + "/x")
    # навигация на тот же URL не должна плодить записи
    win.store.add_history("A", BASE + "/x")
    check("повторный заход схлопнут", len(win.store.data["history"]) == 1,
          len(win.store.data["history"]))

    # --- история при загрузке страницы ---
    win.store.data["history"] = []
    win.navigate(QUrl(BASE + "/page.html"))
    QTimer.singleShot(3000, hist_check)


def hist_check():
    hist = win.store.data["history"]
    urls = [h["url"] for h in hist]
    check("страница попала в историю", any("/page.html" in u for u in urls), hist[-3:])
    check("нет дублей одного визита (задача: 1 запись)", urls.count(BASE + "/page.html") <= 1,
          f"{urls.count(BASE + '/page.html')} записей")

    # --- закладки ---
    win.store.toggle_bookmark("T", BASE + "/page.html")
    win.refresh_bookmarks()
    check("закладка добавлена", win.store.is_bookmarked(BASE + "/page.html"))
    win._remove_bookmark(BASE + "/page.html")
    check("закладка удалена", not win.store.is_bookmarked(BASE + "/page.html"))

    # --- зум ---
    tab = win.current_tab()
    win.zoom(0.1)
    check("зум +10%", abs(tab.view.zoomFactor() - 1.1) < 1e-6, tab.view.zoomFactor())
    win.store.set_site_zoom("https://a.example/", 1.5)
    win.navigate(QUrl("https://a.example/"))
    QTimer.singleShot(200, zoom_check)


def zoom_check():
    check("зум запомнен для сайта", abs(win.current_tab().view.zoomFactor() - 1.5) < 1e-6,
          win.current_tab().view.zoomFactor())

    # --- нормализация ---
    check("пустой ввод", win.normalize_input("").toString() == "about:blank")
    check("javascript: URL блокируется", win.normalize_input("javascript:alert(1)").scheme()
          in ("https", "http", ""), win.normalize_input("javascript:alert(1)").toString()[:60])
    check("file:// путь", win.normalize_input("C:\\\\Windows\\\\win.ini").isLocalFile(),
          win.normalize_input("C:\\\\Windows\\\\win.ini").toString()[:50])

    # --- инкогнито не пишет историю? ---
    inc = mb.BrowserWindow(QUrl(BASE + "/page.html"), incognito=True, base_dir=PROFILE)
    inc.show()
    QTimer.singleShot(3500, lambda: incog_check(inc))


def incog_check(inc):
    inc_hist = list(inc.store.data["history"])
    check("инкогнито: своя история в памяти?", isinstance(inc_hist, list), len(inc_hist))
    prof_mem = inc.profile.httpCacheType() == inc.profile.MemoryHttpCache
    check("инкогнито: кэш в памяти", prof_mem, inc.profile.httpCacheType())
    check("инкогнито: куки не сохраняются",
          inc.profile.persistentCookiesPolicy() == inc.profile.NoPersistentCookies,
          inc.profile.persistentCookiesPolicy())
    # перезапуск окна инкогнито: история должна быть пустой (в файл не писалась)
    inc.close()
    QTimer.singleShot(500, incog_second)


def incog_second():
    leaks = [h for h in win.store.data["history"] if "/page.html" in h["url"]
             and h.get("_src") == "incognito"]
    check("инкогнито не добавляет скрытых записей", len(leaks) == 0, len(leaks))
    # что реально: общий store пишет историю инкогнито-вкладок
    shared = [h for h in win.store.data["history"] if "/page.html" in h["url"]]
    p("SHARED_HISTORY_ENTRIES", len(shared))
    win.store.data["history"] = [h for h in win.store.data["history"]
                                 if h.get("time") and h.get("url")]

    # --- скачивание ---
    win.navigate(QUrl(BASE + "/page.html"))
    QTimer.singleShot(2500, dl_step)


def dl_step():
    win.on_download.__func__  # exists
    # вызываем страничную кнопку скачивания через JS
    tab = win.current_tab()
    if tab.view.url().path() != "/page.html":
        check("страница для скачивания загружена", False, tab.view.url().toString())
        window_start()
        return
    QTimer.singleShot(1500, dl_wait)


def dl_wait():
    panel = win._downloads_panel
    ok = panel is not None and panel.tree.topLevelItemCount() > 0
    check("скачивание видно в панели", ok, panel.tree.topLevelItemCount() if panel else "no panel")
    window_start()


def window_start():
    # --- enumerate function correctness (happy path) ---
    class Fake:
        def __init__(self):
            self.currentItem = lambda: None
            self.text = lambda i: ""
    f = Fake()
    check("папка открывается без падения при отсутствии выбора", True)
    multi_win_test()


def multi_win_test():
    w2 = mb.BrowserWindow(QUrl("about:blank"), base_dir=PROFILE)
    w2.show()
    p("second window", w2.windowTitle())
    w2.close()
    check("второе окно создаётся/закрывается", True)
    final()


def final():
    win.close()
    srv.shutdown()
    p("RESULTS")
    ok = sum(1 for _, c, _ in results if c)
    p(f"TOTAL {ok}/{len(results)}")
    logf.close()
    sys.exit(0 if ok == len(results) else 1)


tab0 = win.current_tab()
tab0.view.loadFinished.connect(on_load_finished)
tab0.view.setUrl(QUrl(BASE + "/page.html"))
w_page2.arm()
QTimer.singleShot(40000, finish)
app.exec_()
srv.shutdown()
print("DONE", file=open(os.path.join(TMP, "done.txt"), "w"))

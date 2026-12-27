import os
import sys

from PyQt5.QtCore import Qt, QUrl, QTimer, QSize
from PyQt5.QtGui import QFont
from PyQt5.QtWidgets import QApplication

QApplication.setAttribute(Qt.AA_ShareOpenGLContexts, True)

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
import multibrowser as mb

OUT = os.path.join(HERE, "screenshots")
os.makedirs(OUT, exist_ok=True)
PROFILE = os.path.join(os.environ.get("TEMP", "."), "mb_shots_profile")

app = QApplication(sys.argv)
app.setStyle("Fusion")

DEMO = """<!doctype html><html><head><meta charset="utf-8">
<style>
body{font-family:'Segoe UI',system-ui,sans-serif;margin:0;background:#fffdf8;color:#1d2430}
header{padding:48px 56px 24px;border-bottom:1px solid #e8e2d6}
h1{font-size:40px;margin:0 0 8px;letter-spacing:-.5px}
p.lead{font-size:16px;color:#5c6675;margin:0;max-width:560px;line-height:1.6}
main{padding:32px 56px;display:grid;grid-template-columns:1fr 1fr;gap:24px}
.card{background:#fff;border:1px solid #e8e2d6;border-radius:14px;padding:22px}
.card h2{font-size:17px;margin:0 0 10px}
.card p{font-size:14px;color:#5c6675;line-height:1.6;margin:0}
.tag{display:inline-block;background:#eef3ff;color:#2f5fd0;border-radius:20px;
 padding:3px 10px;font-size:12px;margin-bottom:12px}
</style></head><body>
<header><h1>Демо-страница MultiBrowser</h1>
<p class="lead">Обычная страница, отрисованная встроенным движком Chromium. Так выглядит
веб-контент внутри окна нашего браузера.</p></header>
<main>
<div class="card"><span class="tag">Вкладки</span><h2>Вертикальная панель</h2>
<p>Заголовок и домен каждой вкладки, активная подсвечена.</p></div>
<div class="card"><span class="tag">Адрес</span><h2>Омнибокс</h2>
<p>URL, домен или поисковый запрос в одной строке.</p></div>
<div class="card"><span class="tag">Приватность</span><h2>Блокировка рекламы</h2>
<p>Запросы к рекламным хостам блокируются до загрузки.</p></div>
<div class="card"><span class="tag">Снимки</span><h2>Ctrl+Shift+S</h2>
<p>PNG только окна браузера — без остального рабочего стола.</p></div>
</main></body></html>"""


def make(url=None, vertical=True):
    win = mb.BrowserWindow(QUrl("about:blank"), base_dir=PROFILE)
    win.store.path = os.path.join(PROFILE, "profile.json")
    win.store.data = {
        "history": [
            {"title": "Демо-страница MultiBrowser", "url": "https://demo.local/page",
             "time": "2026-11-04T09:12:00"},
            {"title": "Хабр — новости", "url": "https://habr.com/ru/all/",
             "time": "2026-11-04T09:03:00"},
            {"title": "Example Domain", "url": "https://example.com",
             "time": "2026-11-03T18:41:00"},
        ],
        "bookmarks": [
            {"title": "Хабр", "url": "https://habr.com"},
            {"title": "GitHub", "url": "https://github.com"},
            {"title": "Википедия", "url": "https://ru.wikipedia.org"},
        ],
        "settings": {"home": "https://demo.local/page", "vertical_tabs": vertical,
                     "restore_session": False, "adblock": True, "suggestions": True,
                     "last_urls": ["https://demo.local/page"]},
        "zoom": {},
    }
    win.store.save()
    win.refresh_bookmarks()
    win.apply_settings()
    win.resize(1280, 800)
    win.setStyleSheet(mb.DARK_QSS + "QMainWindow{background:#15171c;}")
    win.show()
    return win


def shot(win, name):
    QApplication.processEvents()
    pix = win.grab_window_image()
    path = os.path.join(OUT, name)
    ok = pix.save(path)
    print(f"{'OK ' if ok else 'ERR'} {name} {pix.width()}x{pix.height()} "
          f"{os.path.getsize(path) if os.path.exists(path) else 0} bytes", flush=True)
    return path


win = make()
tab = win.current_tab()
tab.view.setUrl(QUrl("about:blank"))
tab.view.setHtml(DEMO, QUrl("https://demo.local/page"))
win.store.add_history("Демо-страница MultiBrowser", "https://demo.local/page")
win.history_panel.refresh()
win.on_url_changed(QUrl("https://demo.local/page"))

state = {"stage": 0}


def step():
    st = state["stage"]
    if st == 0:
        shot(win, "01-main-window.png")
        win.new_tab(QUrl("about:blank"), background=True)
        win.new_tab(QUrl("about:blank"), background=True)
        win.tabs.setTabText(1, "Хабр — новости")
        win.tabs.setTabIcon(1, mb.favicon_from_letter("https://habr.com"))
        win.tabs.setTabText(2, "GitHub")
        win.tabs.setTabIcon(2, mb.favicon_from_letter("https://github.com"))
        win.refresh_vertical_tabs()
        win.show_bookmarks()
    elif st == 1:
        shot(win, "02-bookmarks-sidebar.png")
        win.show_history()
    elif st == 2:
        shot(win, "03-history-sidebar.png")
        win.show_find()
    elif st == 3:
        tab.show_find()
        tab.find_input.setText("движком")
        tab._find_next()
    elif st == 4:
        shot(win, "04-find-in-page.png")
        tab.hide_find()
        win._downloads_panel = mb.DownloadsPanel(win)
        win._downloads_panel.resize(680, 300)
        win._downloads_panel.show()
    elif st == 5:
        shot(win._downloads_panel, "05-downloads-window.png")
        win.store.settings["vertical_tabs"] = False
        win.apply_settings()
    elif st == 6:
        shot(win, "06-tabs-mode.png")
        dlg = mb.SettingsDialog(win)
        dlg.resize(470, 380)
        dlg.show()
        win._settings_dlg = dlg
    elif st == 7:
        shot(win._settings_dlg, "07-settings-window.png")
        win._settings_dlg.close()
    elif st == 8:
        win.close()
        win2 = make() if False else None
        app.quit()
        return
    state["stage"] += 1
    QTimer.singleShot(900, step)


QTimer.singleShot(2500, step)
QTimer.singleShot(30000, app.quit)
app.exec_()
win.save_screenshot(os.path.join(OUT, "01-main-window-cmd.png"))
print("saved via save_screenshot:", os.path.exists(os.path.join(OUT, "01-main-window-cmd.png")),
      flush=True)

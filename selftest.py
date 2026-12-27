import os
import sys

from PyQt5.QtCore import Qt, QUrl, QTimer
from PyQt5.QtWidgets import QApplication

QApplication.setAttribute(Qt.AA_ShareOpenGLContexts, True)
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import multibrowser as mb

TMP = os.path.join(os.environ.get("TEMP", "."), "mb_v2")
os.makedirs(TMP, exist_ok=True)
PROFILE_DIR = os.path.join(TMP, "profile")
SHOT = os.path.join(TMP, "window.png")

app = QApplication(sys.argv)
app.setStyle("Fusion")
win = mb.BrowserWindow(QUrl("about:blank"), base_dir=PROFILE_DIR)
win.store.path = os.path.join(PROFILE_DIR, "profile.json")
win.store.data = {
    "history": [{"title": "Example Domain", "url": "https://example.com",
                 "time": "2026-11-04T10:00:00"}],
    "bookmarks": [{"title": "Хабр", "url": "https://habr.com"},
                  {"title": "GitHub", "url": "https://github.com"}],
    "settings": {"home": "https://example.com", "vertical_tabs": True,
                 "restore_session": True, "adblock": True, "suggestions": True,
                 "last_urls": ["https://example.com"]},
    "zoom": {},
}
win.store.save()
win.refresh_bookmarks()
win.apply_settings()
win.resize(1280, 780)
win.show()

res = []


def check(name, cond, extra=""):
    res.append(bool(cond))
    print(("PASS " if cond else "FAIL ") + name + (" :: " + str(extra) if extra != "" else ""),
          flush=True)


print("WINDOW OK", win.windowTitle(), flush=True)

# --- настройки и режимы ---
check("вертикальные вкладки включены", win.vert_tabs.isVisible() and win.vert_tabs.count() == 1,
      win.vert_tabs.count())
check("боковая панель закладок", win.bookmarks_list.count() == 2, win.bookmarks_list.count())
check("история загружена", len(win.store.data["history"]) == 1)

# --- нормализация адресов ---
check("домен -> https", win.normalize_input("example.com").toString() == "https://example.com")
check("домен с путём", win.normalize_input("habr.com/ru/all").toString() == "https://habr.com/ru/all")
check("полный url", win.normalize_input("http://a.ru/x").toString() == "http://a.ru/x")
check("localhost", win.normalize_input("localhost:8000").toString() == "http://localhost:8000")
check("запрос -> поиск", "duckduckgo.com/?q=" in win.normalize_input("привет мир").toString())
check("пусто -> blank", win.normalize_input("   ").toString() == "about:blank")

# --- вкладки ---
win.new_tab(QUrl("about:blank"), background=True)
check("две вкладки", win.tabs.count() == 2, win.tabs.count())
check("боковые вкладки синхронны", win.vert_tabs.count() == 2, win.vert_tabs.count())
win.close_tab(1)
check("закрытие вкладки", win.tabs.count() == 1 and win.vert_tabs.count() == 1,
      f"{win.tabs.count()}/{win.vert_tabs.count()}")

# --- вертикальные вкладки выключение ---
win.set_vertical_tabs(False)
check("вертикальные вкладки скрыты", not win.vert_tabs.isVisible())
win.set_vertical_tabs(True)
check("вертикальные вкладки возвращены", win.vert_tabs.isVisible())

# --- закладки ---
tab = win.current_tab()
tab.view.setUrl(QUrl("https://example.com"))
win.store.toggle_bookmark("Example Domain", "https://example.com")
win.refresh_bookmarks()
check("закладка добавлена", win.store.is_bookmarked("https://example.com"))
check("список закладок", win.bookmarks_list.count() == 3, win.bookmarks_list.count())
win.update_star("https://example.com")
check("звезда закрашена", win.star.text() == "★", win.star.text())
win._remove_bookmark("https://example.com")
check("закладка удалена", not win.store.is_bookmarked("https://example.com"))

# --- подсказки ---
sugg = win.store.suggestions("hab")
check("подсказки из закладок/истории", any("habr" in s for s in sugg), sugg)

# --- история ---
win.store.add_history("Example Domain", "https://example.com")
win.store.add_history("Example Domain", "https://example.com")
check("дубли истории схлопнуты", len(win.store.data["history"]) == 1,
      len(win.store.data["history"]))
win.store.add_history("Тест", "https://test.ru")
check("фильтр истории", len(win.store.search_history("test.ru")) == 1)
win.history_panel.refresh()
check("панель истории", win.history_panel.list.count() == 2, win.history_panel.list.count())
win.store.remove_history("https://test.ru")
check("удаление записи", len(win.store.search_history("test.ru")) == 0)

# --- зум по сайту ---
tab.view.setUrl(QUrl("https://example.com"))
win.zoom(0.1)
check("зум применён", abs(tab.view.zoomFactor() - 1.1) < 1e-6, tab.view.zoomFactor())
check("зум сохранён для сайта", abs(win.store.site_zoom("https://example.com") - 1.1) < 1e-6,
      win.store.site_zoom("https://example.com"))
win.zoom(0)
check("зум сброшен", abs(tab.view.zoomFactor() - 1.0) < 1e-6 and
      abs(win.store.site_zoom("https://example.com") - 1.0) < 1e-6)

# --- блокировщик ---
win.set_adblock(True)
check("блокировщик включён", win.interceptor.enabled)
check("рекламный хост в списке",
      any(h.endswith("doubleclick.net") for h in mb.AD_HOSTS))

# --- панели ---
win.show_find()
check("поиск по странице открыт", tab.findbar.isVisible())
win.hide_find()
check("поиск по странице закрыт", not tab.findbar.isVisible())
win._downloads_panel = mb.DownloadsPanel(win)
check("панель загрузок — отдельное окно", win._downloads_panel.isWindow() and
      win._downloads_panel.tree.columnCount() == 4)
dlg = mb.SettingsDialog(win)
check("диалог настроек", dlg.home.text().startswith("https://")
      and len(dlg.findChildren(mb.QCheckBox)) == 4)
dlg.deleteLater()

# --- сохранение профиля ---
win.store.save()
loaded = mb.DataStore(PROFILE_DIR)
loaded.load()
check("профиль перечитывается", loaded.home() == "https://example.com", loaded.home())

# --- настройки применяются ---
win.store.settings["vertical_tabs"] = False
win.store.settings["adblock"] = False
win.store.save()
win.apply_settings()
check("apply_settings выключает вертикальные вкладки", not win.vert_tabs.isVisible())
check("apply_settings выключает блокировщик", not win.interceptor.enabled)
win.store.settings["vertical_tabs"] = True
win.store.settings["adblock"] = True
win.apply_settings()
check("apply_settings возвращает режимы", win.vert_tabs.isVisible() and win.interceptor.enabled)

# --- реальная загрузка и снимок окна ---
PAGE = ("data:text/html;charset=utf-8,<html><head><meta charset='utf-8'>"
        "<style>body{font-family:sans-serif;background:#fafafa;color:#222;padding:40px}"
        "h1{font-size:30px}</style></head><body><h1>Страница проверки</h1>"
        "<p>Проверка отрисовки движка Chromium.</p></body></html>")


def finish(ok):
    check("страница отрисована", ok)
    pix = win.grab_window_image()
    saved = pix.save(SHOT)
    check("снимок окна сохранён", saved and os.path.getsize(SHOT) > 20000,
          f"{pix.width()}x{pix.height()} bytes={os.path.getsize(SHOT) if os.path.exists(SHOT) else 0}")
    check("снимок — только окно, не экран", pix.width() <= win.width() + 60 and
          pix.height() <= win.height() + 60, f"{pix.width()}x{pix.height()}")
    bad = win.save_screenshot(os.path.join(TMP, "window2.png"))
    check("save_screenshot с путём", bad and os.path.exists(os.path.join(TMP, "window2.png")))
    app.quit()


tab.view.loadFinished.connect(finish)
tab.view.setUrl(QUrl(PAGE))
QTimer.singleShot(25000, app.quit)
executed = app.exec_()

print(f"\nИТОГО: {sum(res)}/{len(res)}", flush=True)
print("SHOT", SHOT, flush=True)
sys.exit(0 if all(res) else 1)

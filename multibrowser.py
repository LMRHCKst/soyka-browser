import json
import os
import re
import sys
from datetime import datetime

from PyQt5.QtCore import QEvent, QStringListModel, QSize, Qt, QUrl, QStandardPaths
from PyQt5.QtGui import QColor, QFont, QIcon, QKeySequence, QPainter, QPixmap
from PyQt5.QtWidgets import (QAction, QApplication, QCheckBox, QCompleter,
                             QDialog, QDialogButtonBox, QFileDialog,
                             QHBoxLayout, QLabel, QLineEdit, QListWidget,
                             QListWidgetItem, QMainWindow, QMenu, QMessageBox,
                             QProgressBar, QPushButton, QShortcut, QSpinBox,
                             QSplitter, QStyle, QTabWidget, QToolBar,
                             QToolButton, QTreeWidget, QTreeWidgetItem,
                             QVBoxLayout, QWidget, QSizePolicy)
from PyQt5.QtWebEngineCore import QWebEngineUrlRequestInterceptor
from PyQt5.QtWebEngineWidgets import (QWebEngineDownloadItem, QWebEnginePage,
                                      QWebEngineProfile, QWebEngineSettings,
                                      QWebEngineView)

APP_NAME = "MultiBrowser"
APP_VERSION = "2.0"
HOME_URL = "https://duckduckgo.com/"
SEARCH_URL = "https://duckduckgo.com/?q={}"
SHORTCUTS_PAGE = """<!doctype html><html><head><meta charset="utf-8">
<style>
body{font-family:'Segoe UI',system-ui,sans-serif;background:#15171c;color:#dfe5ef;margin:0;padding:40px 48px}
h1{font-size:22px;font-weight:600;margin:0 0 4px}
p.sub{color:#7f8a9d;margin:0 0 28px}
.grid{display:grid;grid-template-columns:repeat(auto-fill,minmax(220px,1fr));gap:10px;max-width:900px}
a.tile{display:flex;gap:12px;align-items:center;padding:14px 16px;background:#1d2027;
 border:1px solid #2a2f3a;border-radius:10px;text-decoration:none;color:#e6ebf4}
a.tile:hover{border-color:#4d8dff;background:#20293a}
.ico{width:30px;height:30px;border-radius:8px;display:flex;align-items:center;justify-content:center;
 background:#273244;color:#8ab4ff;font-size:14px;font-weight:700}
.name{font-size:13px}
.host{font-size:11px;color:#6f7a8c}
</style></head><body>
<h1>Новая вкладка</h1><p class="sub">Быстрый доступ</p>
<div class="grid">
<a class="tile" href="https://duckduckgo.com"><div class="ico">D</div><div><div class="name">DuckDuckGo</div><div class="host">duckduckgo.com</div></div></a>
<a class="tile" href="https://ru.wikipedia.org"><div class="ico">W</div><div><div class="name">Википедия</div><div class="host">ru.wikipedia.org</div></div></a>
<a class="tile" href="https://habr.com"><div class="ico">H</div><div><div class="name">Хабр</div><div class="host">habr.com</div></div></a>
<a class="tile" href="https://github.com"><div class="ico">G</div><div><div class="name">GitHub</div><div class="host">github.com</div></div></a>
<a class="tile" href="https://news.ycombinator.com"><div class="ico">Y</div><div><div class="name">Hacker News</div><div class="host">news.ycombinator.com</div></div></a>
<a class="tile" href="https://stackoverflow.com"><div class="ico">S</div><div><div class="name">Stack Overflow</div><div class="host">stackoverflow.com</div></div></a>
<a class="tile" href="https://www.python.org"><div class="ico">Py</div><div><div class="name">Python</div><div class="host">python.org</div></div></a>
<a class="tile" href="https://mdn.mozilla.org"><div class="ico">M</div><div><div class="name">MDN</div><div class="host">developer.mozilla.org</div></div></a>
</div></body></html>"""

DARK_QSS = """
QMainWindow, QWidget#central, QWidget#page { background: #15171c; }
QTabWidget::pane { border: none; background: #15171c; }
QTabWidget#side { background: #101216; }
QTabWidget#side::pane { border: none; border-right: 1px solid #232833; background: #101216; }
QTabBar#side { background: #101216; }
QTabBar#side::tab { background: transparent; color: #7f8a9d; padding: 6px 10px; }
QTabBar#side::tab:selected { color: #e6ebf4; border-bottom: 2px solid #4d8dff; }
QLineEdit#omni {
    background: #22262f; color: #eef2f8; border: 1px solid #333a48;
    border-radius: 14px; padding: 6px 12px; font-size: 13px;
    selection-background-color: #3d7eff;
}
QLineEdit#omni:focus { border: 1px solid #4d8dff; background: #262b36; }
QToolBar { background: #101216; border: none; padding: 4px 6px; spacing: 4px; }
QToolButton { background: transparent; color: #cfd6e4; border-radius: 6px; padding: 5px; }
QToolButton:hover { background: #232833; }
QToolButton:disabled { color: #4a5160; }
QToolButton#tabBtn { text-align: left; padding: 8px 10px; border-radius: 8px; font-size: 12px; }
QToolButton#tabBtn:hover { background: #1d2430; }
QToolButton#tabBtn[active="true"] { background: #26314a; color: #f2f5fa; }
QProgressBar { background: transparent; border: none; max-height: 3px; }
QProgressBar::chunk { background: #4d8dff; }
QLabel#status { color: #6f7a8c; font-size: 11px; padding: 0 8px; }
QMenu { background: #1d2027; color: #dfe5ef; border: 1px solid #2c323f; padding: 4px; }
QMenu::item { padding: 6px 24px 6px 18px; border-radius: 4px; }
QMenu::item:selected { background: #2f3a52; }
QListWidget, QTreeWidget { background: #1a1d24; color: #dfe5ef; border: 1px solid #2c323f; }
QSplitter::handle:horizontal { background: #101216; width: 2px; }
"""


def human_size(num):
    for unit in ("Б", "КБ", "МБ", "ГБ"):
        if num < 1024:
            return f"{num:.0f} {unit}" if unit == "Б" else f"{num:.1f} {unit}"
        num /= 1024.0
    return f"{num:.1f} ТБ"


def _alive(widget):
    try:
        widget.isVisible()
        return True
    except RuntimeError:
        return False


def favicon_from_letter(url, size=16):
    host = QUrl(url).host() or "?"
    letter = host.replace("www.", "")[:1].upper() or "?"
    hue = sum(ord(c) for c in host) % 360
    pix = QPixmap(size, size)
    pix.fill(Qt.transparent)
    p = QPainter(pix)
    p.setRenderHint(QPainter.Antialiasing)
    p.setBrush(QColor.fromHsv(hue, 150, 190))
    p.setPen(Qt.NoPen)
    p.drawRoundedRect(0, 0, size, size, 3, 3)
    p.setPen(QColor("#ffffff"))
    f = QFont()
    f.setPixelSize(max(7, int(size * 0.66)))
    f.setBold(True)
    p.setFont(f)
    p.drawText(pix.rect(), Qt.AlignCenter, letter)
    p.end()
    return QIcon(pix)


class DataStore:
    """История, закладки, настройки, зум по сайтам — JSON-профиль на диске.

    При persist=False данные живут только в памяти (режим инкогнито)."""

    def __init__(self, base_dir=None, persist=True):
        self.persist = persist
        if base_dir is None:
            base_dir = QStandardPaths.writableLocation(QStandardPaths.AppDataLocation) or \
                os.path.join(os.path.expanduser("~"), ".multibrowser")
            base_dir = os.path.join(base_dir, APP_NAME)
        self.dir = base_dir
        os.makedirs(self.dir, exist_ok=True)
        self.path = os.path.join(self.dir, "profile.json")
        self.data = {
            "history": [], "bookmarks": [],
            "settings": {"home": HOME_URL, "vertical_tabs": True, "restore_session": True,
                         "adblock": True, "suggestions": True, "last_urls": [],
                         "history_limit": 800},
            "zoom": {},
        }
        if self.persist:
            self.load()

    def load(self):
        try:
            with open(self.path, "r", encoding="utf-8") as f:
                loaded = json.load(f)
            for k, v in loaded.items():
                if isinstance(v, dict) and isinstance(self.data.get(k), dict):
                    self.data[k].update(v)
                else:
                    self.data[k] = v
        except (FileNotFoundError, json.JSONDecodeError, OSError):
            pass
        if not isinstance(self.data.get("history"), list):
            self.data["history"] = []

    def history_limit(self):
        try:
            return max(50, int(self.settings.get("history_limit", 800)))
        except (TypeError, ValueError):
            return 800

    def save(self):
        if not self.persist:
            return
        hist = self.data.get("history")
        if isinstance(hist, list) and len(hist) > self.history_limit():
            self.data["history"] = hist[-self.history_limit():]
        try:
            tmp = self.path + ".tmp"
            with open(tmp, "w", encoding="utf-8") as f:
                json.dump(self.data, f, ensure_ascii=False, indent=1)
            os.replace(tmp, self.path)
        except OSError:
            pass

    @property
    def settings(self):
        return self.data.setdefault("settings", {})

    def home(self):
        return self.settings.get("home") or HOME_URL

    def add_history(self, title, url):
        if not url or url in ("about:blank",) or url.startswith(("data:", "multi:", "javascript:", "blob:")):
            return
        hist = self.data["history"]
        stamp = datetime.now().isoformat(timespec="seconds")
        if hist and hist[-1].get("url") == url:
            hist[-1]["title"] = title or hist[-1].get("title", "")
            hist[-1]["time"] = stamp
        else:
            hist.append({"title": title or url, "url": url, "time": stamp})
            del hist[:-self.history_limit()]
        last = self.settings.setdefault("last_urls", [])
        if url in last:
            last.remove(url)
        last.insert(0, url)
        del last[40:]
        self.save()

    def search_history(self, query, limit=300):
        q = (query or "").lower().strip()
        out = []
        for h in reversed(self.data["history"]):
            if not q or q in h["url"].lower() or q in h["title"].lower():
                out.append(h)
                if len(out) >= limit:
                    break
        return out

    def clear_history(self, keep_today=False):
        if keep_today:
            today = datetime.now().strftime("%Y-%m-%d")
            self.data["history"] = [h for h in self.data["history"]
                                    if h["time"][:10] >= today]
        else:
            self.data["history"] = []
        self.save()

    def remove_history(self, url):
        self.data["history"] = [h for h in self.data["history"] if h["url"] != url]
        self.save()

    def suggestions(self, prefix, limit=8):
        prefix = (prefix or "").lower().strip()
        if not prefix:
            return []
        seen, out = set(), []
        for h in reversed(self.data["history"]):
            u = h["url"]
            if prefix in u.lower() and u not in seen:
                seen.add(u)
                out.append(u)
                if len(out) >= limit:
                    break
        for b in self.data["bookmarks"]:
            u = b["url"]
            if prefix in u.lower() and u not in seen:
                seen.add(u)
                out.append(u)
                if len(out) >= limit:
                    break
        return out

    def toggle_bookmark(self, title, url):
        for b in self.data["bookmarks"]:
            if b["url"] == url:
                self.data["bookmarks"].remove(b)
                self.save()
                return False
        self.data["bookmarks"].append({"title": title or url, "url": url})
        self.save()
        return True

    def is_bookmarked(self, url):
        return any(b["url"] == url for b in self.data["bookmarks"])

    def site_zoom(self, url):
        host = QUrl(url).host()
        return float(self.data.setdefault("zoom", {}).get(host, 1.0))

    def set_site_zoom(self, url, factor):
        host = QUrl(url).host()
        if not host:
            return
        if abs(factor - 1.0) < 0.001:
            self.data["zoom"].pop(host, None)
        else:
            self.data["zoom"][host] = round(factor, 2)
        self.save()


ALLOWED_SCHEMES = ("http", "https", "file", "ftp", "mailto", "about")


def sanitize_url(text):
    """Оставляет только безопасные схемы; javascript:/data: превращаются в поиск."""
    u = QUrl(text.strip())
    if u.scheme().lower() in ALLOWED_SCHEMES:
        return u
    return None


AD_HOSTS = {
    "doubleclick.net", "googlesyndication.com", "google-analytics.com",
    "adservice.google.com", "adfox.ru", "an.yandex.ru", "mc.yandex.ru",
    "top-fwz1.mail.ru", "ads.adfox.ru", "ad.doubleclick.net",
    "scorecardresearch.com", "quantserve.com", "criteo.com", "taboola.com",
    "outbrain.com", "adnxs.com", "pubmatic.com", "rubiconproject.com",
    "casalemedia.com", "serving-sys.com", "moatads.com", "zedo.com",
    "banners.adfox.ru", "ad.mail.ru", "ads.vk.com", "adsystem.com",
}


class WebPage(QWebEnginePage):
    def __init__(self, profile, parent=None):
        super().__init__(profile, parent)
        self.app = None

    def createWindow(self, _type):
        if self.app:
            return self.app.new_tab(QUrl("about:blank"), background=True).page()
        return super().createWindow(_type)

    def certificateError(self, error):
        if self.app:
            host = error.url().host() or "?"
            self.app.status_message("Ошибка сертификата: " + host)
            self.app.show_certificate_error(host)
        return False

    def javaScriptConsoleMessage(self, level, message, line, source):
        if self.app and level == QWebEnginePage.ErrorMessageLevel:
            self.app.status_message(f"JS: {message} ({line})")

    def acceptNavigationRequest(self, url, ntype, is_main):
        # история пишется только в loadFinished — здесь её не дублируем
        return super().acceptNavigationRequest(url, ntype, is_main)


class Interceptor(QWebEngineUrlRequestInterceptor):
    """Блокировка запросов к рекламным хостам (домен и его поддомены)."""

    def __init__(self, parent=None):
        super().__init__(parent)
        self.enabled = True
        self.blocked = 0

    def interceptRequest(self, info):
        if not self.enabled:
            return
        host = (info.requestUrl().host() or "").lower()
        if not host:
            return
        for bad in AD_HOSTS:
            if host == bad or host.endswith("." + bad):
                info.block(True)
                self.blocked += 1
                return


class BrowserTab(QWidget):
    def __init__(self, app, profile, url=None, parent=None):
        super().__init__(parent)
        self.app = app
        self.view = QWebEngineView(self)
        page = WebPage(profile, self.view)
        page.app = app
        self.view.setPage(page)
        self.findbar = QWidget(self)
        self.findbar.hide()
        lay = QVBoxLayout(self)
        lay.setContentsMargins(0, 0, 0, 0)
        lay.setSpacing(0)
        lay.addWidget(self.findbar)
        lay.addWidget(self.view)

        fbrow = QHBoxLayout(self.findbar)
        fbrow.setContentsMargins(8, 4, 8, 4)
        self.find_input = QLineEdit()
        self.find_input.setPlaceholderText("Найти на странице…")
        self.find_input.setStyleSheet("background:#22262f;color:#eef2f8;border:1px solid #333a48;"
                                      "border-radius:6px;padding:4px 8px;")
        btn_css = ("background:#22262f;color:#cfd6e4;border:1px solid #333a48;"
                   "border-radius:6px;padding:3px;")
        self.find_prev = QPushButton("↑")
        self.find_next = QPushButton("↓")
        self.find_close = QPushButton("✕")
        for b in (self.find_prev, self.find_next, self.find_close):
            b.setFixedWidth(30)
            b.setStyleSheet(btn_css)
        fbrow.addWidget(self.find_input)
        fbrow.addWidget(self.find_prev)
        fbrow.addWidget(self.find_next)
        fbrow.addWidget(self.find_close)
        self.find_input.textChanged.connect(self._on_find_text)
        self.find_input.returnPressed.connect(self._find_next)
        self.find_next.clicked.connect(self._find_next)
        self.find_prev.clicked.connect(self._find_prev)
        self.find_close.clicked.connect(self.hide_find)

        self.view.titleChanged.connect(app.on_title_changed)
        self.view.urlChanged.connect(app.on_url_changed)
        self.view.iconChanged.connect(app.on_icon_changed)
        self.view.loadStarted.connect(app.on_load_started)
        self.view.loadProgress.connect(app.on_load_progress)
        self.view.loadFinished.connect(app.on_load_finished)
        self.view.page().fullScreenRequested.connect(self._fullscreen)
        self.view.page().linkHovered.connect(lambda l: app.status_message(l))

        s = self.view.settings()
        s.setAttribute(QWebEngineSettings.JavascriptEnabled, True)
        s.setAttribute(QWebEngineSettings.PluginsEnabled, True)
        s.setAttribute(QWebEngineSettings.FullScreenSupportEnabled, True)
        s.setAttribute(QWebEngineSettings.ScrollAnimatorEnabled, True)
        s.setAttribute(QWebEngineSettings.LocalStorageEnabled, True)
        s.setAttribute(QWebEngineSettings.JavascriptCanOpenWindows, True)
        s.setAttribute(QWebEngineSettings.PlaybackRequiresUserGesture, False)

        self._url_override = None
        if url:
            self.load(url)

    def navigate_str(self, text):
        self.view.setUrl(QUrl(text))

    def load(self, url):
        if isinstance(url, str):
            self._url_override = url if url.startswith("multi:") else None
            if url.startswith("multi:"):
                url = QUrl("about:blank")
            else:
                url = QUrl(url)
            self.view.setUrl(url)
        else:
            self.view.setUrl(url)

    def current_url(self):
        if self._url_override:
            return self._url_override
        return self.view.url().toString()

    def _on_find_text(self, text):
        self.view.findText(text or "")

    def _find_next(self):
        if self.find_input.text():
            self.view.findText(self.find_input.text())

    def _find_prev(self):
        if self.find_input.text():
            self.view.findText(self.find_input.text(), QWebEnginePage.FindBackward)

    def show_find(self):
        self.findbar.show()
        self.find_input.setFocus()
        self.find_input.selectAll()

    def hide_find(self):
        self.findbar.hide()
        self.view.setFocus()

    def _fullscreen(self, request):
        request.accept()
        on = request.toggleOn()
        target = self.window()
        if on:
            target.showFullScreen()
            self.view.setFocus()
        else:
            target.showNormal()
            target.setWindowState(Qt.WindowActive)


class DownloadsPanel(QWidget):
    def __init__(self, parent=None):
        super().__init__(parent, Qt.Window)
        self.setWindowTitle("Загрузки")
        self.setMinimumSize(680, 380)
        self.setAttribute(Qt.WA_DeleteOnClose)
        self.setStyleSheet("background:#15171c;color:#e6ebf4;")
        lay = QVBoxLayout(self)
        title = QLabel("Загрузки")
        title.setStyleSheet("font-size:16px;font-weight:600;padding:6px;")
        lay.addWidget(title)
        self.tree = QTreeWidget()
        self.tree.setHeaderLabels(["Файл", "Размер", "Состояние", "Путь"])
        self.tree.setColumnWidth(0, 240)
        self.tree.setColumnWidth(1, 90)
        self.tree.setColumnWidth(2, 120)
        lay.addWidget(self.tree)
        row = QWidget()
        rl = QHBoxLayout(row)
        self.open_btn = QPushButton("Открыть")
        self.dir_btn = QPushButton("Открыть папку")
        self.open_btn.clicked.connect(self._open_file)
        self.dir_btn.clicked.connect(self._open_dir)
        rl.addStretch(1)
        rl.addWidget(self.open_btn)
        rl.addWidget(self.dir_btn)
        lay.addWidget(row)

    def add(self, item):
        name = os.path.basename(item.path()) or "download"
        it = QTreeWidgetItem([name, "", "0 %", item.path()])
        it.setData(0, Qt.UserRole, item)
        self.tree.addTopLevelItem(it)
        self.tree.scrollToItem(it)
        item.receivedBytesChanged.connect(lambda: self._update(item))
        item.totalBytesChanged.connect(lambda: self._update(item))
        item.downloadProgress.connect(lambda r, t: self._update(item))
        item.stateChanged.connect(lambda st: self._state(item, st))
        return it

    def _row(self, item):
        for i in range(self.tree.topLevelItemCount()):
            it = self.tree.topLevelItem(i)
            if it.data(0, Qt.UserRole) is item:
                return it
        return None

    def _ensure(self, item):
        it = self._row(item)
        if it is None:
            it = self.add(item)
        return it

    def _update(self, item):
        it = self._ensure(item)
        if it is None:
            return
        recv, total = item.receivedBytes(), item.totalBytes()
        it.setText(1, human_size(total) if total else human_size(recv))
        if total:
            it.setText(2, f"{int(recv * 100 / total)} %")

    def _state(self, item, state):
        it = self._ensure(item)
        names = {
            QWebEngineDownloadItem.DownloadCompleted: "Готово",
            QWebEngineDownloadItem.DownloadCancelled: "Отменено",
            QWebEngineDownloadItem.DownloadInterrupted: "Ошибка",
            QWebEngineDownloadItem.DownloadInProgress: "Загрузка…",
            QWebEngineDownloadItem.DownloadRequested: "Загрузка…",
        }
        if state == QWebEngineDownloadItem.DownloadCompleted:
            it.setText(2, "Готово")
            it.setText(1, human_size(item.receivedBytes()))
        elif state != QWebEngineDownloadItem.DownloadInProgress:
            it.setText(2, names.get(state, "—"))

    def _open_file(self):
        sel = self.tree.currentItem()
        if not sel:
            return
        from PyQt5.QtGui import QDesktopServices
        QDesktopServices.openUrl(QUrl.fromLocalFile(sel.text(3)))

    def _open_dir(self):
        from PyQt5.QtGui import QDesktopServices
        sel = self.tree.currentItem()
        path = sel.text(3) if sel and sel.text(3) else \
            QStandardPaths.writableLocation(QStandardPaths.DownloadLocation)
        QDesktopServices.openUrl(QUrl.fromLocalFile(os.path.dirname(path) or path))


class HistoryPanel(QWidget):
    def __init__(self, app, parent=None):
        super().__init__(parent)
        self.app = app
        self.setStyleSheet("background:#15171c;")
        lay = QVBoxLayout(self)
        self.filter = QLineEdit()
        self.filter.setPlaceholderText("Фильтр по истории…")
        self.filter.setStyleSheet("background:#22262f;color:#eef2f8;border:1px solid #333a48;"
                                  "border-radius:6px;padding:5px 8px;")
        self.filter.textChanged.connect(self.refresh)
        lay.addWidget(self.filter)
        self.list = QListWidget()
        self.list.itemActivated.connect(self._open)
        self.list.itemDoubleClicked.connect(self._open)
        self.list.setContextMenuPolicy(Qt.CustomContextMenu)
        self.list.customContextMenuRequested.connect(self._menu)
        lay.addWidget(self.list, 1)
        row = QWidget()
        rl = QHBoxLayout(row)
        rl.setContentsMargins(0, 0, 0, 0)
        self.clear_btn = QPushButton("Очистить")
        self.clear_btn.clicked.connect(self._clear)
        rl.addWidget(self.clear_btn)
        lay.addWidget(row)
        self.refresh()

    def refresh(self):
        self.list.clear()
        for h in self.app.store.search_history(self.filter.text()):
            it = QListWidgetItem(f"{h['time'].replace('T', ' ')[:16]}   {h['url']}")
            it.setToolTip(h["url"])
            it.setData(Qt.UserRole, h["url"])
            self.list.addItem(it)

    def _open(self, item):
        self.app.navigate(QUrl(item.data(Qt.UserRole)))

    def _menu(self, pos):
        item = self.list.itemAt(pos)
        if not item:
            return
        m = QMenu(self)
        m.addAction("Открыть", lambda: self._open(item))
        m.addAction("Открыть в новой вкладке",
                    lambda: self.app.new_tab(QUrl(item.data(Qt.UserRole)), background=False))
        m.addAction("Удалить запись", lambda: (self.app.store.remove_history(item.data(Qt.UserRole)),
                                               self.refresh()))
        m.exec_(self.list.mapToGlobal(pos))

    def _clear(self):
        box = QMessageBox(self)
        box.setWindowTitle("Очистить историю")
        box.setText("Что удалить из истории?")
        all_btn = box.addButton("Всё", QMessageBox.DestructiveRole)
        today_btn = box.addButton("Оставить сегодняшнее", QMessageBox.AcceptRole)
        box.addButton("Отмена", QMessageBox.RejectRole)
        box.exec_()
        if box.clickedButton() is all_btn:
            self.app.store.clear_history(keep_today=False)
        elif box.clickedButton() is today_btn:
            self.app.store.clear_history(keep_today=True)
        else:
            return
        self.refresh()


class SettingsDialog(QDialog):
    def __init__(self, window):
        super().__init__(window)
        self.window = window
        self.setWindowTitle("Настройки MultiBrowser")
        self.setMinimumWidth(470)
        self.setStyleSheet("background:#15171c;color:#dfe5ef;QLineEdit{background:#22262f;"
                           "color:#eef2f8;border:1px solid #333a48;border-radius:6px;padding:5px 8px;}")
        lay = QVBoxLayout(self)
        s = window.store.settings

        lay.addWidget(QLabel("Домашняя страница"))
        self.home = QLineEdit(s.get("home", HOME_URL))
        lay.addWidget(self.home)

        self.vertical = QCheckBox("Вертикальные вкладки (боковая панель)")
        self.vertical.setChecked(bool(s.get("vertical_tabs", True)))
        lay.addWidget(self.vertical)

        self.restore = QCheckBox("Восстанавливать вкладки прошлой сессии")
        self.restore.setChecked(bool(s.get("restore_session", True)))
        lay.addWidget(self.restore)

        self.adblock = QCheckBox("Блокировать рекламные хосты")
        self.adblock.setChecked(bool(s.get("adblock", True)))
        lay.addWidget(self.adblock)

        self.suggest = QCheckBox("Подсказки из истории при вводе адреса")
        self.suggest.setChecked(bool(s.get("suggestions", True)))
        lay.addWidget(self.suggest)

        lay.addWidget(QLabel("Записей истории для хранения"))
        self.hist_limit = QSpinBox()
        self.hist_limit.setRange(50, 5000)
        self.hist_limit.setSingleStep(50)
        self.hist_limit.setValue(int(s.get("history_limit", 800)))
        lay.addWidget(self.hist_limit)

        buttons = QDialogButtonBox(QDialogButtonBox.Save | QDialogButtonBox.Cancel)
        buttons.accepted.connect(self._save)
        buttons.rejected.connect(self.reject)
        lay.addWidget(buttons)

    def _save(self):
        s = self.window.store.settings
        text = self.home.text().strip() or HOME_URL
        if "://" not in text:
            text = "https://" + text
        s["home"] = text
        s["vertical_tabs"] = self.vertical.isChecked()
        s["restore_session"] = self.restore.isChecked()
        s["adblock"] = self.adblock.isChecked()
        s["suggestions"] = self.suggest.isChecked()
        s["history_limit"] = self.hist_limit.value()
        self.window.store.save()
        self.window.apply_settings()
        self.accept()


class BrowserWindow(QMainWindow):
    def __init__(self, start_url=None, incognito=False, base_dir=None):
        super().__init__()
        self.incognito = incognito
        self.store = DataStore(base_dir, persist=not incognito)
        self.setWindowTitle("MultiBrowser" + (" — инкогнито" if incognito else ""))
        self.resize(1360, 860)
        self.setStyleSheet(DARK_QSS)
        self.thumb_cache = {}

        if incognito:
            self.profile = QWebEngineProfile("incognito", self)
            self.profile.setHttpCacheType(QWebEngineProfile.MemoryHttpCache)
            self.profile.setPersistentCookiesPolicy(QWebEngineProfile.NoPersistentCookies)
            self.profile.setOffTheRecord(True) if hasattr(self.profile, "setOffTheRecord") else None
        else:
            self.profile = QWebEngineProfile.defaultProfile()
        self.interceptor = Interceptor(self.profile)
        self.profile.setUrlRequestInterceptor(self.interceptor)
        self.interceptor.enabled = bool(self.store.settings.get("adblock", True))
        try:
            self.profile.downloadRequested.connect(self.on_download)
        except AttributeError:
            pass

        self.central = QWidget()
        self.central.setObjectName("central")
        outer = QVBoxLayout(self.central)
        outer.setContentsMargins(0, 0, 0, 0)
        outer.setSpacing(0)
        self.setCentralWidget(self.central)

        self.body = QSplitter(Qt.Horizontal)
        self.body.setChildrenCollapsible(True)
        outer.addWidget(self.body, 1)

        self.vert_tabs = QTabWidget()
        self.vert_tabs.setObjectName("side")
        self.vert_tabs.setUsesScrollButtons(True)
        self.vert_tabs.setDocumentMode(True)
        self.vert_tabs.tabBar().setObjectName("side")
        self.vert_tabs.tabBar().setExpanding(False)
        self.vert_tabs.setMinimumWidth(190)
        self.vert_tabs.setMaximumWidth(340)
        self.body.addWidget(self.vert_tabs)

        self.tabs = QTabWidget()
        self.tabs.setTabsClosable(True)
        self.tabs.setMovable(True)
        self.tabs.setDocumentMode(True)
        self.tabs.tabCloseRequested.connect(self.close_tab)
        self.tabs.currentChanged.connect(self.on_tab_changed)
        self.body.addWidget(self.tabs)
        self.body.setStretchFactor(0, 0)
        self.body.setStretchFactor(1, 1)

        self.side_btn = QToolButton()
        self.side_btn.setText("☰")
        self.side_btn.setPopupMode(QToolButton.InstantPopup)
        self.side_btn.setToolTip("Закладки, история, настройки")
        self.bookmarks_list = QListWidget()
        self.bookmarks_list.itemActivated.connect(self._open_bookmark)
        self.bookmarks_list.itemDoubleClicked.connect(self._open_bookmark)
        self.bookmarks_list.setContextMenuPolicy(Qt.CustomContextMenu)
        self.bookmarks_list.customContextMenuRequested.connect(self._bookmark_menu)
        self.history_panel = HistoryPanel(self)
        self.side_stack = QTabWidget()
        self.side_stack.setObjectName("side")
        self.side_stack.tabBar().setObjectName("side")
        self.side_stack.setDocumentMode(True)
        self.side_stack.addTab(self.bookmarks_list, "Закладки")
        self.side_stack.addTab(self.history_panel, "История")
        self.side_stack.setMinimumWidth(230)
        self.side_stack.setMaximumWidth(360)
        self.body.addWidget(self.side_stack)
        self.body.setStretchFactor(2, 0)

        self.progress = QProgressBar()
        self.progress.setRange(0, 100)
        self.progress.setTextVisible(False)
        self.progress.hide()
        outer.addWidget(self.progress)

        bottom = QWidget()
        bl = QHBoxLayout(bottom)
        bl.setContentsMargins(0, 0, 0, 0)
        self.status = QLabel("Готово")
        self.status.setObjectName("status")
        self.blocked_label = QLabel("")
        self.blocked_label.setObjectName("status")
        bl.addWidget(self.status, 1)
        bl.addWidget(self.blocked_label)
        outer.addWidget(bottom)

        self._build_menus()
        self._build_shortcuts()
        self._downloads_panel = None
        self.refresh_bookmarks()
        self.apply_settings()

        urls = self._restore_urls() if start_url is None else [start_url]
        if not urls:
            urls = [self.store.home()]
        for u in urls:
            self.new_tab(u if isinstance(u, QUrl) else QUrl(u), background=True)
        self.tabs.setCurrentIndex(0)
        self.on_tab_changed(0)
        self._refresh_blocked()

    # ---------- построение UI ----------
    def _build_menus(self):
        mbar = self.menuBar()
        mbar.setStyleSheet("QMenuBar{background:#101216;color:#cfd6e4;}"
                           "QMenuBar::item:selected{background:#232833;}")

        file_menu = mbar.addMenu("Файл")
        file_menu.addAction("Новая вкладка", self.new_tab_home, QKeySequence("Ctrl+T"))
        file_menu.addAction("Новое окно", self.new_window, QKeySequence("Ctrl+N"))
        file_menu.addAction("Окно инкогнито", self.new_incognito_window,
                            QKeySequence("Ctrl+Shift+N"))
        file_menu.addAction("Открыть файл…", self.open_file, QKeySequence("Ctrl+O"))
        file_menu.addSeparator()
        file_menu.addAction("Сохранить страницу…", self.save_page, QKeySequence("Ctrl+S"))
        file_menu.addAction("Снимок окна…", self.save_screenshot, QKeySequence("Ctrl+Shift+S"))
        file_menu.addAction("Печать…", self.print_page, QKeySequence("Ctrl+P"))
        file_menu.addSeparator()
        file_menu.addAction("Выход", self.close, QKeySequence("Ctrl+Q"))

        edit_menu = mbar.addMenu("Правка")
        self.find_action = QAction("Найти на странице", self)
        self.find_action.setShortcut(QKeySequence.Find)
        self.find_action.triggered.connect(self.show_find)
        edit_menu.addAction(self.find_action)
        edit_menu.addAction("Найти далее", self.find_next, QKeySequence("F3"))
        edit_menu.addAction("Найти ранее", self.find_prev, QKeySequence("Shift+F3"))

        view_menu = mbar.addMenu("Вид")
        view_menu.addAction("Увеличить", lambda: self.zoom(0.1), QKeySequence("Ctrl+="))
        view_menu.addAction("Уменьшить", lambda: self.zoom(-0.1), QKeySequence("Ctrl+-"))
        view_menu.addAction("Сбросить масштаб", lambda: self.zoom(0), QKeySequence("Ctrl+0"))
        view_menu.addSeparator()
        self.act_vertical = QAction("Вертикальные вкладки", self, checkable=True)
        self.act_vertical.setChecked(bool(self.store.settings.get("vertical_tabs", True)))
        self.act_vertical.triggered.connect(lambda on: self.set_vertical_tabs(on))
        view_menu.addAction(self.act_vertical)
        self.act_side = QAction("Боковая панель (закладки/история)", self, checkable=True)
        self.act_side.toggled.connect(lambda on: self.side_stack.setVisible(on))
        view_menu.addAction(self.act_side)

        tools_menu = mbar.addMenu("Инструменты")
        tools_menu.addAction("Закладки", self.show_bookmarks)
        tools_menu.addAction("История", self.show_history, QKeySequence("Ctrl+H"))
        tools_menu.addAction("Загрузки", self.show_downloads, QKeySequence("Ctrl+J"))
        tools_menu.addAction("Настройки…", self.show_settings, QKeySequence("Ctrl+,"))
        tools_menu.addSeparator()
        self.act_adblock = QAction("Блокировка рекламы", self, checkable=True)
        self.act_adblock.setChecked(bool(self.store.settings.get("adblock", True)))
        self.act_adblock.toggled.connect(self.set_adblock)
        tools_menu.addAction(self.act_adblock)
        tools_menu.addAction("Скачать исходный код страницы", self.save_page_source)
        tools_menu.addAction("Инструменты разработчика", self.dev_tools, QKeySequence("F12"))

        help_menu = mbar.addMenu("Справка")
        help_menu.addAction("Горячие клавиши", self.show_shortcuts, QKeySequence("F1"))
        help_menu.addAction("О программе", self.about)

        self._build_toolbar()

    def _build_toolbar(self):
        tb = QToolBar("Навигация", self)
        tb.setMovable(False)
        tb.setIconSize(QSize(18, 18))
        self.addToolBar(tb)
        self.toolbar = tb

        self.act_back = QAction(self.style().standardIcon(QStyle.SP_ArrowBack), "Назад", self)
        self.act_back.triggered.connect(lambda: self._call_view("back"))
        self.act_fwd = QAction(self.style().standardIcon(QStyle.SP_ArrowForward), "Вперёд", self)
        self.act_fwd.triggered.connect(lambda: self._call_view("forward"))
        self.act_reload = QAction(self.style().standardIcon(QStyle.SP_BrowserReload),
                                  "Обновить", self)
        self.act_reload.triggered.connect(self.reload_page)
        self.act_stop = QAction(self.style().standardIcon(QStyle.SP_BrowserStop), "Стоп", self)
        self.act_stop.triggered.connect(lambda: self._call_view("stop"))
        self.act_home = QAction(self.style().standardIcon(QStyle.SP_DirHomeIcon), "Домой", self)
        self.act_home.triggered.connect(self.go_home)
        for a in (self.act_back, self.act_fwd, self.act_reload, self.act_stop, self.act_home):
            tb.addAction(a)
        tb.addSeparator()

        self.omni = QLineEdit()
        self.omni.setObjectName("omni")
        self.omni.setPlaceholderText("Введите адрес или поисковый запрос")
        self.omni.returnPressed.connect(self.on_omni_return)
        self.omni.setMinimumWidth(420)
        self.omni.installEventFilter(self)
        self.completer = QCompleter([], self)
        self.completer.setCaseSensitivity(Qt.CaseInsensitive)
        self.completer.setFilterMode(Qt.MatchContains)
        self.completer.activated.connect(self._suggestion_activated)
        tb.addWidget(self.omni)

        self.star = QAction("☆", self)
        self.star.setToolTip("Добавить в закладки (Ctrl+D)")
        self.star.triggered.connect(self.toggle_bookmark)
        tb.addAction(self.star)

        self.new_tab_action = QAction("+", self)
        self.new_tab_action.setToolTip("Новая вкладка (Ctrl+T)")
        self.new_tab_action.triggered.connect(self.new_tab_home)
        tb.addAction(self.new_tab_action)

        self.zoom_label = QToolButton()
        self.zoom_label.setText("100%")
        self.zoom_label.setToolTip("Масштаб сайта — нажмите для сброса")
        self.zoom_label.clicked.connect(lambda: self.zoom(0))
        tb.addWidget(self.zoom_label)

        self.menu_btn = QToolButton()
        self.menu_btn.setText("☰")
        self.menu_btn.setPopupMode(QToolButton.InstantPopup)
        menu = QMenu(self)
        menu.addAction("Новая вкладка", self.new_tab_home, QKeySequence("Ctrl+T"))
        menu.addAction("Окно инкогнито", self.new_incognito_window, QKeySequence("Ctrl+Shift+N"))
        menu.addSeparator()
        menu.addAction("Закладки", self.show_bookmarks, QKeySequence("Ctrl+B"))
        menu.addAction("История", self.show_history, QKeySequence("Ctrl+H"))
        menu.addAction("Загрузки", self.show_downloads, QKeySequence("Ctrl+J"))
        menu.addSeparator()
        menu.addAction("Снимок окна…", self.save_screenshot, QKeySequence("Ctrl+Shift+S"))
        menu.addAction("Настройки…", self.show_settings, QKeySequence("Ctrl+,"))
        menu.addSeparator()
        menu.addAction(self.act_adblock)
        menu.addAction(self.act_vertical)
        menu.addSeparator()
        menu.addAction("Выход", self.close, QKeySequence("Ctrl+Q"))
        self.menu_btn.setMenu(menu)
        tb.addWidget(self.menu_btn)

    def _build_shortcuts(self):
        pairs = [
            ("Ctrl+T", self.new_tab_home),
            ("Ctrl+N", self.new_window),
            ("Ctrl+Shift+N", self.new_incognito_window),
            ("Ctrl+W", lambda: self.close_tab(self.tabs.currentIndex())),
            ("Ctrl+H", self.show_history),
            ("Ctrl+J", self.show_downloads),
            ("Ctrl+B", self.show_bookmarks),
            ("Ctrl+,", self.show_settings),
            ("F5", self.reload_page),
            ("Ctrl+R", self.reload_page),
            ("Alt+Left", lambda: self._call_view("back")),
            ("Alt+Right", lambda: self._call_view("forward")),
            ("Ctrl+D", self.toggle_bookmark),
            ("Ctrl+L", self.focus_omni),
            ("Ctrl+F", self.show_find),
            ("F3", self.find_next),
            ("Shift+F3", self.find_prev),
            ("F12", self.dev_tools),
            ("Ctrl+Tab", self.next_tab),
            ("Ctrl+Shift+Tab", self.prev_tab),
            ("Ctrl+=", lambda: self.zoom(0.1)),
            ("Ctrl+-", lambda: self.zoom(-0.1)),
            ("Ctrl+0", lambda: self.zoom(0)),
            ("Ctrl+Shift+S", self.save_screenshot),
            ("Escape", self.hide_find),
        ]
        for keys, fn in pairs:
            sc = QShortcut(QKeySequence(keys), self)
            sc.activated.connect(fn)

    # ---------- событие фильтра омнибокса ----------
    def eventFilter(self, obj, event):
        if obj is self.omni and event.type() == QEvent.KeyPress:
            if event.key() == Qt.Key_Escape:
                self.focus_view()
                return True
        return super().eventFilter(obj, event)

    # ---------- настройки ----------
    def apply_settings(self):
        vertical = bool(self.store.settings.get("vertical_tabs", True))
        self.set_vertical_tabs(vertical)
        ad = bool(self.store.settings.get("adblock", True))
        self.interceptor.enabled = ad
        self.act_adblock.setChecked(ad)
        self.omni.setCompleter(self.completer
                               if self.store.settings.get("suggestions", True) else None)

    def set_vertical_tabs(self, on):
        self.vert_tabs.setVisible(on)
        self.act_vertical.setChecked(on)
        self.store.settings["vertical_tabs"] = bool(on)
        self.store.save()
        self.refresh_vertical_tabs()

    def set_adblock(self, on):
        self.interceptor.enabled = bool(on)
        self.store.settings["adblock"] = bool(on)
        self.store.save()
        self.act_adblock.setChecked(bool(on))
        self._refresh_blocked()

    def _refresh_blocked(self):
        n = self.interceptor.blocked
        self.blocked_label.setText(f"Заблокировано запросов: {n}" if n else "")

    # ---------- вкладки ----------
    def current_tab(self):
        w = self.tabs.currentWidget()
        return w if isinstance(w, BrowserTab) else None

    def new_tab(self, url=None, background=False):
        tab = BrowserTab(self, self.profile)
        idx = self.tabs.addTab(tab, "Новая вкладка")
        self.tabs.setTabIcon(idx, favicon_from_letter("about:blank"))
        if url is not None:
            tab.load(url if isinstance(url, str) else url)
        if not background:
            self.tabs.setCurrentIndex(idx)
            self.focus_omni()
        self.refresh_vertical_tabs()
        return tab.view

    def new_tab_home(self):
        self.new_tab(QUrl(self.store.home()))

    def close_tab(self, index):
        if index < 0:
            return
        tab = self.tabs.widget(index)
        self.tabs.removeTab(index)
        if tab:
            tab.deleteLater()
        self.refresh_vertical_tabs()
        if self.tabs.count() == 0:
            self.new_tab_home()

    def next_tab(self):
        self.tabs.setCurrentIndex((self.tabs.currentIndex() + 1) % max(1, self.tabs.count()))

    def prev_tab(self):
        self.tabs.setCurrentIndex((self.tabs.currentIndex() - 1) % max(1, self.tabs.count()))

    def refresh_vertical_tabs(self):
        on = bool(self.store.settings.get("vertical_tabs", True))
        self.vert_tabs.setVisible(on)
        if not on:
            return
        self.vert_tabs.blockSignals(True)
        while self.vert_tabs.count():
            w = self.vert_tabs.widget(0)
            self.vert_tabs.removeTab(0)
            w.deleteLater()
        for i in range(self.tabs.count()):
            tab = self.tabs.widget(i)
            title = self.tabs.tabText(i)
            raw = getattr(tab, "display_url", "") or ""
            sub = ""
            if raw and not raw.startswith("about:"):
                sub = QUrl(raw).host() or raw[:24]
            btn = QToolButton()
            btn.setObjectName("tabBtn")
            btn.setText(f"{title}\n{sub}" if sub else title)
            btn.setIcon(self.tabs.tabIcon(i))
            btn.setIconSize(QSize(14, 14))
            btn.setToolButtonStyle(Qt.ToolButtonTextBesideIcon)
            btn.setCheckable(True)
            btn.setChecked(tab is self.current_tab())
            btn.setSizePolicy(QSizePolicy.Expanding, QSizePolicy.Preferred)
            btn.setFixedHeight(46)
            btn.setStyleSheet(
                "QToolButton#tabBtn{text-align:left;padding:6px 8px;border-radius:8px;"
                "font-size:12px;color:#9aa3b2;}"
                "QToolButton#tabBtn:hover{background:#1d2430;}"
                "QToolButton#tabBtn:checked{background:#26314a;color:#f2f5fa;}")
            btn.clicked.connect(lambda _=False, idx=i: self.tabs.setCurrentIndex(idx))
            self.vert_tabs.addTab(btn, "")
        self.vert_tabs.setCurrentIndex(self.tabs.currentIndex())
        self.vert_tabs.blockSignals(False)
        self.vert_tabs.setCurrentIndex(self.tabs.currentIndex())
        self.vert_tabs.blockSignals(False)

    def on_tab_changed(self, index):
        tab = self.current_tab()
        self.refresh_vertical_tabs()
        if not tab:
            return
        title = tab.view.title() or "Новая вкладка"
        self.setWindowTitle(f"{title} — MultiBrowser" + (" (инкогнито)" if self.incognito else ""))
        url = tab.current_url()
        self.omni.blockSignals(True)
        self.omni.setText("" if url.startswith("about:blank") else url)
        self.omni.blockSignals(False)
        tab.view.setZoomFactor(self.store.site_zoom(url))
        self._sync_nav_ui(tab)

    def _sync_nav_ui(self, tab):
        self.act_back.setEnabled(tab.view.history().canGoBack())
        self.act_fwd.setEnabled(tab.view.history().canGoForward())
        url = tab.current_url()
        self.update_star(url)
        self.zoom_label.setText(f"{int(round(tab.view.zoomFactor() * 100))}%")

    def update_star(self, url):
        filled = self.store.is_bookmarked(url)
        self.star.setText("★" if filled else "☆")
        self.star.setToolTip("Убрать из закладок" if filled else "Добавить в закладки")

    # ---------- навигация ----------
    def normalize_input(self, text):
        text = (text or "").strip()
        if not text:
            return QUrl("about:blank")
        if text == "multi:newtab":
            return QUrl("about:blank")
        if re.match(r"^(localhost|127\.0\.0\.1|0\.0\.0\.0)(:\d+)?(/|$)", text):
            return QUrl("http://" + text)
        if re.match(r"^\d{1,3}(\.\d{1,3}){3}(:\d+)?(/|$)", text):
            return QUrl("http://" + text)
        if re.match(r"^[a-zA-Z][a-zA-Z0-9+.-]*:", text) and not re.match(r"^[a-zA-Z]:[\\/]", text):
            safe = sanitize_url(text)
            if safe is not None:
                return safe
        if os.path.exists(text):
            return QUrl.fromLocalFile(os.path.abspath(text))
        if re.match(r"^[\w-]+(\.[\w-]+)+\.?" + r"(/|$|:\d+)", text):
            return QUrl("https://" + text)
        return QUrl(SEARCH_URL.format(QUrl.toPercentEncoding(text).data().decode()))

    def on_omni_return(self):
        self.navigate(self.normalize_input(self.omni.text()))

    def _suggestion_activated(self, text):
        self.omni.setText(text)
        self.navigate(self.normalize_input(text))

    def _update_completer(self, text):
        self.completer.setModel(QStringListModel(self.store.suggestions(text), self))
        self.completer.complete()

    def navigate(self, url):
        tab = self.current_tab()
        if not tab:
            return
        tab.load(url if isinstance(url, str) else url)
        self.focus_view()

    def focus_view(self):
        tab = self.current_tab()
        if tab:
            tab.view.setFocus()

    def focus_omni(self):
        self.omni.setFocus()
        self.omni.selectAll()
        if self.store.settings.get("suggestions", True):
            text = self.omni.text().strip()
            if len(text) >= 2:
                from PyQt5.QtCore import QStringListModel
                self.completer.setModel(QStringListModel(self.store.suggestions(text), self))
                self.completer.complete()

    def _call_view(self, name):
        tab = self.current_tab()
        if tab:
            getattr(tab.view, name)()

    def reload_page(self):
        tab = self.current_tab()
        if not tab:
            return
        tab.view.reload() if tab.view.url().toString() != "about:blank" else tab.load(
            QUrl(self.store.home()))

    def go_home(self):
        self.navigate(QUrl(self.store.home()))

    def zoom(self, delta):
        tab = self.current_tab()
        if not tab:
            return
        cur = tab.view.zoomFactor()
        factor = 1.0 if delta == 0 else max(0.25, min(3.0, round(cur + delta, 2)))
        tab.view.setZoomFactor(factor)
        self.store.set_site_zoom(tab.current_url(), factor)
        self.zoom_label.setText(f"{int(round(factor * 100))}%")

    def show_find(self):
        tab = self.current_tab()
        if tab:
            tab.show_find()

    def hide_find(self):
        tab = self.current_tab()
        if tab:
            tab.hide_find()

    def find_next(self):
        tab = self.current_tab()
        if tab and tab.findbar.isVisible():
            tab._find_next()

    def find_prev(self):
        tab = self.current_tab()
        if tab and tab.findbar.isVisible():
            tab._find_prev()

    # ---------- события страницы ----------
    def _tab_for_view(self, view):
        for i in range(self.tabs.count()):
            t = self.tabs.widget(i)
            if t and t.view is view:
                return i, t
        return -1, None

    def on_title_changed(self, title):
        idx, tab = self._tab_for_view(self.sender())
        if tab is None:
            return
        self.tabs.setTabText(idx, (title or "Новая вкладка")[:36])
        self.tabs.setTabToolTip(idx, title or "")
        tab.display_url = tab.view.url().toString()
        if tab is self.current_tab():
            self.setWindowTitle(f"{title} — MultiBrowser" +
                                (" (инкогнито)" if self.incognito else ""))
        self.refresh_vertical_tabs()

    def on_url_changed(self, url):
        idx, tab = self._tab_for_view(self.sender())
        if tab is None:
            return
        if tab is self.current_tab():
            text = tab.current_url()
            if not self.omni.hasFocus():
                self.omni.setText("" if text.startswith("about:blank") else text)
            self._sync_nav_ui(tab)

    def on_icon_changed(self, icon):
        idx, tab = self._tab_for_view(self.sender())
        if tab is None:
            return
        ic = icon if not icon.isNull() else favicon_from_letter(tab.view.url().toString())
        self.tabs.setTabIcon(idx, ic)
        self.refresh_vertical_tabs()

    def on_load_started(self):
        self.progress.show()
        self.progress.setValue(0)
        self.act_reload.setVisible(False)
        self.act_stop.setVisible(True)
        self.status_message("Загрузка…")

    def on_load_progress(self, p):
        self.progress.setValue(p)

    def on_load_finished(self, ok):
        self.progress.hide()
        self.act_reload.setVisible(True)
        self.act_stop.setVisible(False)
        idx, tab = self._tab_for_view(self.sender())
        if not ok:
            self.status_message("Не удалось загрузить страницу")
            return
        self.status_message("Готово")
        if tab:
            tab.display_url = tab.view.url().toString()
            self.store.add_history(tab.view.title(), tab.view.url().toString())
            self.history_panel.refresh()
            self._sync_nav_ui(tab)
            self.refresh_vertical_tabs()
        self._refresh_blocked()

    def status_message(self, text):
        self.status.setText((text or "")[:160])

    # ---------- закладки ----------
    def toggle_bookmark(self):
        tab = self.current_tab()
        if not tab:
            return
        url = tab.view.url().toString()
        if url in ("", "about:blank"):
            return
        added = self.store.toggle_bookmark(tab.view.title(), url)
        self.update_star(url)
        self.refresh_bookmarks()
        self.status_message("Добавлено в закладки" if added else "Удалено из закладок")

    def refresh_bookmarks(self):
        self.bookmarks_list.clear()
        for b in self.store.data["bookmarks"]:
            it = QListWidgetItem(b["title"][:42] or b["url"])
            it.setIcon(favicon_from_letter(b["url"]))
            it.setToolTip(b["url"])
            it.setData(Qt.UserRole, b["url"])
            self.bookmarks_list.addItem(it)

    def _open_bookmark(self, item):
        self.navigate(QUrl(item.data(Qt.UserRole)))

    def _bookmark_menu(self, pos):
        item = self.bookmarks_list.itemAt(pos)
        if not item:
            return
        m = QMenu(self)
        m.addAction("Открыть", lambda: self.navigate(QUrl(item.data(Qt.UserRole))))
        m.addAction("Открыть в новой вкладке",
                    lambda: self.new_tab(QUrl(item.data(Qt.UserRole)), background=False))
        m.addAction("Удалить", lambda: self._remove_bookmark(item.data(Qt.UserRole)))
        m.exec_(self.bookmarks_list.mapToGlobal(pos))

    def _remove_bookmark(self, url):
        self.store.data["bookmarks"] = [b for b in self.store.data["bookmarks"]
                                        if b["url"] != url]
        self.store.save()
        self.refresh_bookmarks()
        self.update_star(self.current_tab().current_url() if self.current_tab() else "")

    # ---------- панели ----------
    def show_bookmarks(self):
        self.side_stack.setVisible(True)
        self.act_side.setChecked(True)
        self.side_stack.setCurrentWidget(self.bookmarks_list)

    def show_history(self):
        self.side_stack.setVisible(True)
        self.act_side.setChecked(True)
        self.side_stack.setCurrentWidget(self.history_panel)
        self.history_panel.filter.setFocus()

    def show_downloads(self):
        try:
            alive = self._downloads_panel is not None and self._downloads_panel.isVisible()
        except RuntimeError:
            alive = False
            self._downloads_panel = None
        if not alive:
            self._downloads_panel = DownloadsPanel(self)
        self._downloads_panel.show()
        self._downloads_panel.raise_()
        self._downloads_panel.activateWindow()

    def on_download(self, item):
        try:
            target_dir = QStandardPaths.writableLocation(QStandardPaths.DownloadLocation)
            os.makedirs(target_dir, exist_ok=True)
            name = os.path.basename(item.path()) or "download"
            path = os.path.join(target_dir, name)
            stem, ext = os.path.splitext(path)
            n = 1
            while os.path.exists(path):
                path = f"{stem} ({n}){ext}"
                n += 1
            item.setPath(path)
        except Exception:
            pass
        item.accept()
        self.show_downloads()
        self._downloads_panel.add(item)

    def show_settings(self):
        dlg = SettingsDialog(self)
        dlg.exec_()

    def _track_window(self, w):
        self._windows = [x for x in getattr(self, "_windows", [])
                         if _alive(x)]
        self._windows.append(w)
        w.destroyed.connect(lambda *_: self._prune_windows())

    def _prune_windows(self):
        self._windows = [x for x in getattr(self, "_windows", []) if _alive(x)]

    def new_window(self):
        w = BrowserWindow(self.store.home(), base_dir=self.store.dir)
        self._track_window(w)
        w.show()

    def new_incognito_window(self):
        w = BrowserWindow(self.store.home(), incognito=True, base_dir=self.store.dir)
        self._track_window(w)
        w.show()

    def show_certificate_error(self, host):
        QMessageBox.warning(self, "Безопасность подключения",
                            f"Не удалось проверить сертификат сайта <b>{host}</b>.\n"
                            "Подключение отклонено: содержимое может быть подменено.")

    # ---------- файлы и снимки ----------
    def open_file(self):
        path, _ = QFileDialog.getOpenFileName(
            self, "Открыть файл",
            QStandardPaths.writableLocation(QStandardPaths.HomeLocation),
            "Все файлы (*.*);;Веб-страницы (*.html *.htm)")
        if path:
            self.navigate(QUrl.fromLocalFile(path))

    def save_page(self):
        tab = self.current_tab()
        if not tab:
            return
        path, _ = QFileDialog.getSaveFileName(self, "Сохранить страницу", "page.html",
                                              "Веб-страница (*.html);;Все файлы (*.*)")
        if path:
            tab.view.page().save(path, QWebEngineDownloadItem.CompleteHtmlSaveFormat)

    def save_page_source(self):
        tab = self.current_tab()
        if not tab:
            return
        path, _ = QFileDialog.getSaveFileName(self, "Сохранить исходный код", "source.html",
                                              "HTML (*.html);;Все файлы (*.*)")
        if not path:
            return

        def done(source):
            try:
                with open(path, "w", encoding="utf-8") as f:
                    f.write(source)
                self.status_message(f"Сохранено: {path}")
            except OSError as e:
                QMessageBox.warning(self, "Ошибка", str(e))

        tab.view.page().toHtml(done)

    def print_page(self):
        tab = self.current_tab()
        if not tab:
            return
        from PyQt5.QtPrintSupport import QPrinter, QPrintDialog
        printer = QPrinter()
        dlg = QPrintDialog(printer, self)
        if dlg.exec_() == QPrintDialog.Accepted:
            tab.view.page().print(printer, lambda ok: self.status_message("Печать отправлена"))

    def grab_window_image(self):
        """Снимок только окна браузера (без остального экрана)."""
        handle = self.windowHandle()
        if handle is not None and handle.screen() is not None:
            pix = handle.screen().grabWindow(int(handle.winId()))
            if not pix.isNull() and pix.width() > 10:
                return pix
        return self.grab()

    def save_screenshot(self, path=None):
        pix = self.grab_window_image()
        if path is None:
            default_dir = QStandardPaths.writableLocation(QStandardPaths.PicturesLocation) or \
                QStandardPaths.writableLocation(QStandardPaths.HomeLocation)
            default = os.path.join(default_dir, f"multibrowser-{datetime.now():%Y%m%d-%H%M%S}.png")
            path, _ = QFileDialog.getSaveFileName(self, "Сохранить снимок окна", default,
                                                  "PNG (*.png);;JPEG (*.jpg)")
        if path:
            ok = pix.save(path)
            if ok:
                self.status_message(f"Снимок окна сохранён: {path}")
            else:
                QMessageBox.warning(self, "Снимок", "Не удалось сохранить файл.")
            return ok
        return False

    def show_shortcuts(self):
        self.new_tab(QUrl("multi:shortcuts"))
        tab = self.current_tab()
        if tab:
            tab.view.setHtml(SHORTCUTS_PAGE, QUrl("multi:shortcuts"))

    def dev_tools(self):
        tab = self.current_tab()
        if not tab:
            return
        dev = QWebEngineView()
        dev.setWindowTitle("Инструменты разработчика")
        dev.resize(1000, 620)
        tab.view.page().setDevToolsPage(dev.page())
        dev.setAttribute(Qt.WA_DeleteOnClose)
        dev.show()
        self._dev = dev

    def about(self):
        QMessageBox.about(
            self, "О программе MultiBrowser",
            f"<h3>MultiBrowser {APP_VERSION}</h3>"
            "<p>Собственный браузер на Python + PyQt5 + QtWebEngine (Chromium 87).</p>"
            "<p>Вертикальные вкладки, инкогнито, закладки, история с фильтром, загрузки, "
            "блокировка рекламных хостов, масштаб по сайту, снимок окна, DevTools.</p>"
            "<p>F1 — список горячих клавиш.</p>")

    # ---------- сессия ----------
    def _restore_urls(self):
        if self.incognito or not self.store.settings.get("restore_session", True):
            return []
        urls = self.store.settings.get("open_tabs") or []
        return [u for u in urls if u and not u.startswith("multi:")]

    def closeEvent(self, event):
        if not self.incognito:
            urls = []
            for i in range(self.tabs.count()):
                tab = self.tabs.widget(i)
                if tab:
                    u = tab.view.url().toString()
                    if u and not u.startswith("about:") and not u.startswith("data:"):
                        urls.append(u)
            self.store.settings["open_tabs"] = urls[:50]
        self.store.save()
        super().closeEvent(event)


def main():
    args = [a for a in sys.argv[1:] if not a.startswith("--")]
    sys.argv = [sys.argv[0]] + args
    QApplication.setAttribute(Qt.AA_EnableHighDpiScaling, True)
    QApplication.setAttribute(Qt.AA_UseHighDpiPixmaps, True)
    QApplication.setAttribute(Qt.AA_ShareOpenGLContexts, True)
    app = QApplication(sys.argv)
    app.setApplicationName(APP_NAME)
    app.setStyle("Fusion")
    start = None
    if len(args) > 1:
        a = args[1]
        start = QUrl(a) if "://" in a else QUrl("https://" + a)
    win = BrowserWindow(start)
    win.show()
    sys.exit(app.exec_())


if __name__ == "__main__":
    main()

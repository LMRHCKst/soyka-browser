import os
import sys
import time

from PyQt5.QtCore import QEventLoop, Qt, QTimer, QUrl
from PyQt5.QtWidgets import QApplication

QApplication.setAttribute(Qt.AA_ShareOpenGLContexts, True)


def wait(ms):
    loop = QEventLoop()
    QTimer.singleShot(ms, loop.quit)
    loop.exec_()


def settle(view, ms=8000):
    loop = QEventLoop()
    view.loadFinished.connect(lambda ok: QTimer.singleShot(300, loop.quit))
    QTimer.singleShot(ms, loop.quit)
    loop.exec_()

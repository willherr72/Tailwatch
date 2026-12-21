"""Run under dbus-run-session and Xvfb with a private session bus and display."""
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import time

import dbus.service
from dbus.mainloop.glib import DBusGMainLoop
from gi.repository import GLib


WATCHER = "org.kde.StatusNotifierWatcher"


class Tray(dbus.service.Object):
    icon = None
    host_checks = 0

    @dbus.service.method("org.freedesktop.DBus.Properties", in_signature="ss", out_signature="v")
    def Get(self, interface, name):
        assert (interface, name) == (WATCHER, "IsStatusNotifierHostRegistered")
        # At login the watcher can be missing, then running without a tray host.
        self.host_checks += 1
        if self.host_checks == 1:
            raise dbus.DBusException("Watcher starting", name="org.freedesktop.DBus.Error.ServiceUnknown")
        return dbus.Boolean(self.host_checks >= 3)

    @dbus.service.method(WATCHER, in_signature="s")
    def RegisterStatusNotifierItem(self, service):
        self.icon = bus.get_object(service, "/StatusNotifierItem", introspect=False)


def visible():
    result = subprocess.run(["xdotool", "search", "--onlyvisible", "--name", "^Tailwatch"], capture_output=True)
    return result.stdout.strip()


def wait_for(check):
    deadline = time.monotonic() + 10
    while not check():
        assert viewer.poll() is None, "Viewer exited unexpectedly"
        assert time.monotonic() < deadline, f"Timed out waiting for {check.__name__}"
        GLib.MainContext.default().iteration(False)
        time.sleep(0.025)


DBusGMainLoop(set_as_default=True)
bus = dbus.SessionBus()
tray = Tray(dbus.service.BusName(WATCHER, bus, do_not_queue=True), "/StatusNotifierWatcher")
command = [str(Path(sys.argv[1]).resolve() / "Tailwatch")]
with tempfile.TemporaryDirectory() as config:
    env = dict(os.environ, XDG_CONFIG_HOME=config, TAILWATCH_TAILSCALE="/bin/false")
    viewer = subprocess.Popen(command, env=env)
    try:
        wait_for(lambda: tray.icon is not None or visible())
        assert not visible(), "Viewer opened a regular window before the tray was ready"
        properties = dbus.Interface(tray.icon, "org.freedesktop.DBus.Properties")
        assert properties.Get("org.kde.StatusNotifierItem", "Status") == "Active"
        assert properties.Get("org.kde.StatusNotifierItem", "Id") == "Tailwatch"
        activate = tray.icon.get_dbus_method("Activate", "org.kde.StatusNotifierItem")
        activate(0, 0, signature="ii")
        wait_for(visible)
        window = visible()
        subprocess.run(["xdotool", "windowfocus", window, "key", "Escape"], check=True)
        wait_for(lambda: not visible())

        launch = subprocess.Popen(command, env=env)
        try:
            wait_for(lambda: launch.poll() is not None)
            assert launch.returncode == 0
        finally:
            if launch.poll() is None:
                launch.kill()
                launch.wait()
        wait_for(visible)
        assert visible() == window, "Second launch created a different window"
        activate(0, 0, signature="ii")
        wait_for(lambda: not visible())
        activate(0, 0, signature="ii")
        wait_for(visible)
        subprocess.run(["xdotool", "windowfocus", window, "key", "ctrl+q"], check=True)
        assert viewer.wait(timeout=10) == 0
    finally:
        if viewer.poll() is None:
            viewer.kill()
            viewer.wait()
print("Linux tray startup, activation, dismissal, second launch and quit passed.")

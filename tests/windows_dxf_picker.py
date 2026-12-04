"""Process-bound Windows native DXF dialog input for acceptance tests."""

from _ctypes import COMError

from pywinauto.uia_defines import NoPatternInterfaceError


def choose_dxf(windows, wait, title, target, key="{ENTER}"):
    """Read back the exact filename, then submit exactly once."""
    def dialog_now():
        return next((w for w in windows() if w.window_text() == title), None)

    def filename(dialog):
        matching = [e for e in dialog.descendants(control_type="Edit")
                    if e.is_enabled() and e.is_visible()
                    and (e.element_info.automation_id in ("1148", "1001")
                         or "file name" in e.window_text().lower())]
        return matching[0] if matching else None

    text = str(target)
    dialog = wait(dialog_now, title)
    field = wait(lambda: filename(dialog), "native filename")
    try:
        # Set the real filename field as one operation so shell auto-complete
        # cannot rebuild the edit provider once per typed character.
        field.iface_value.SetValue(text)
    except (NoPatternInterfaceError, COMError):
        field.set_focus()
        field.type_keys("^a", set_foreground=True)
        field.type_keys(text, with_spaces=True, pause=0.01, set_foreground=True)

    def verified_field():
        latest_dialog = dialog_now()
        if latest_dialog is None:
            return None
        current = filename(latest_dialog)
        if current is None:
            return None
        try:
            return current if current.iface_value.CurrentValue == text else None
        except (NoPatternInterfaceError, COMError):
            # Win32 shell may temporarily replace the edit provider after
            # filling a path. Wait for a fresh, process-owned field.
            return None

    latest = wait(verified_field, f"exact native filename for {title}")
    latest.type_keys(key, set_foreground=True)
    wait(lambda: dialog_now() is None, title + " closed")

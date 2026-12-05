"""Process-bound Windows native DXF dialog input for acceptance tests."""
from _ctypes import COMError

from pywinauto.uia_defines import NoPatternInterfaceError


def choose_dxf(windows, wait, title, target, key="{ENTER}"):
    """Drive the filename edit and actual native dialog action, not the app."""
    def dialog_now():
        return next((w for w in windows() if w.window_text() == title), None)

    def read_filename(expected=None):
        # The native shell can replace this UIA subtree between an edit and
        # Open. Retry an observation, never replay a keyboard or Save action.
        try:
            dialog = dialog_now()
            if dialog is None:
                return None
            field = next((e for e in dialog.descendants(control_type="Edit")
                          if e.is_enabled() and e.is_visible()
                          and (e.element_info.automation_id in ("1148", "1001")
                               or "file name" in e.window_text().lower())), None)
            if field is not None and (expected is None or field.iface_value.CurrentValue == expected):
                return field
        except NoPatternInterfaceError:
            return None
        except COMError as error:
            if error.hresult & 0xFFFFFFFF != 0x80040201:
                raise
            # The edit's accessibility provider was temporarily unavailable.
            return None
        return None

    cancel = key == "{ESC}"
    text = " ".join(f'"{path}"' for path in target) if isinstance(target, (tuple, list)) else str(target)
    print(f"Native picker: waiting for {title}", flush=True)
    dialog = wait(dialog_now, title)
    print(f"Native picker: matched {title}", flush=True)
    if not cancel:
        # Use the same keyboard edit as a person. SetValue can report the
        # requested text while the native Save dialog still has the suggested
        # filename queued, so it is not sufficient for this acceptance test.
        field = wait(read_filename, "native filename")
        field.set_focus()
        field.type_keys("^a", set_foreground=True)
        field.type_keys(text, with_spaces=True, pause=0.01, set_foreground=True)
        wait(lambda: read_filename(text), f"exact native filename for {title}")
        print(f"Native picker: filename verified for {title}", flush=True)

    # Open uses the same verified filename/Enter sequence as the original
    # native CAD-N roundtrip. Its Open split button has a child DropDown,
    # whose accessible text can be "Open" even though it only expands a menu.
    if not cancel and not title.startswith("Сохранить"):
        field = wait(lambda: read_filename(text), "exact native filename before Open")
        field.type_keys("{ENTER}", set_foreground=True)
        action_id = "filename Enter"
    else:
        def action_button():
            current = dialog_now()
            if current is None:
                return None
            expected_id = "2" if cancel else "1"
            allowed_labels = {"cancel", "отмена"} if cancel else {"save", "сохранить"}
            buttons = [b for b in current.descendants()
                       if b.element_info.control_type in ("Button", "SplitButton")
                       and b.is_enabled() and b.is_visible()
                       and b.element_info.automation_id != "DropDown"]
            return next((b for b in buttons if b.element_info.automation_id == expected_id),
                        next((b for b in buttons
                              if b.window_text().replace("&", "").casefold() in allowed_labels), None))

        action = wait(action_button, "native Cancel" if cancel else "native Save button")
        action_id = action.element_info.automation_id
        action.click_input()

    try:
        wait(lambda: dialog_now() is None, title + " closed")
        print(f"Native picker: closed {title}", flush=True)
    except RuntimeError as err:
        labels = [w.window_text() for w in windows()]
        raise RuntimeError(f"Native dialog stayed open after {action_id}; "
                           f"requested {text!r}; remaining windows: {labels!r}") from err

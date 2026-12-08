"""Work with the actual DXF drawer toggles in native Windows checks."""
import subprocess
import time

from pywinauto import Desktop

SECTIONS = (
    "DxfImportSection", "DxfProjectSection", "DxfLayoutSection",
    "DxfRepairSection", "DxfTransformSection", "DxfGeometrySection", "DxfModelSection",
)


def by_id(window, identity):
    return next((control for control in window.descendants()
                 if control.element_info.automation_id == identity), None)


def wait_main(process, timeout=12):
    deadline = time.monotonic() + timeout
    while process.poll() is None and time.monotonic() < deadline:
        for window in Desktop(backend="uia").windows(process=process.pid, visible_only=True):
            if window.window_text().startswith("AI CutPro —") and by_id(window, SECTIONS[0]):
                return window
        time.sleep(0.2)
    raise RuntimeError("AI CutPro main window with DXF drawers did not open")


def show_tools(args, **kwargs):
    """Expand the public controls before older probes use advanced commands."""
    process = subprocess.Popen(args, **kwargs)
    try:
        window = wait_main(process)
        controls = {c.element_info.automation_id: c for c in window.descendants()
                    if c.element_info.automation_id in SECTIONS}
        if set(controls) != set(SECTIONS):
            raise RuntimeError(f"DXF drawers missing from automation: {set(SECTIONS)-set(controls)}")
        for identity in SECTIONS:
            toggle = controls[identity].iface_toggle
            if toggle.CurrentToggleState == 0:
                toggle.Toggle()
        return process
    except Exception:
        if process.poll() is None:
            process.terminate()
            process.wait(timeout=5)
        raise


def verify_layout(executable):
    """Check compact startup, fixed status footer and no scrollbar overlay."""
    process = subprocess.Popen([str(executable)], cwd=executable.parent)
    try:
        window = wait_main(process)
        win32 = Desktop(backend="win32").window(handle=window.handle)
        for width, height in ((1050, 690), (1400, 820)):
            win32.move_window(x=0, y=0, width=width, height=height, repaint=True)
            time.sleep(0.35)
            controls = {x.element_info.automation_id: x for x in window.descendants()}
            for identity in SECTIONS:
                if controls[identity].iface_toggle.CurrentToggleState != 0:
                    raise RuntimeError(f"{identity} was expanded on first use")
            common = next(b for b in window.descendants(control_type="Button")
                          if b.window_text() == "Открыть DXF (предпросмотр)")
            if not common.is_visible() or common.rectangle().height() <= 0:
                raise RuntimeError("DXF Open not visible while drawers are collapsed")
            utilization = controls["DxfSidebarUtilization"].rectangle()
            waste = controls["DxfSidebarWaste"].rectangle()
            action = controls["SaveMainActionButton"].rectangle()
            if not (utilization.height() > 0 and waste.height() > 0 and
                    utilization.bottom <= waste.top and waste.bottom < action.top):
                raise RuntimeError(f"Stats overlap footer at {width}x{height}: "
                                   f"{utilization}, {waste}, {action}")

            history = controls["DxfTransformSection"].iface_toggle
            history.Toggle()
            time.sleep(0.35)
            undo = by_id(window, "DxfUndoHistoryButton")
            redo = by_id(window, "DxfRedoHistoryButton")
            if undo is None or redo is None:
                raise RuntimeError(f"History actions missing at {width}x{height}")
            ur, rr = undo.rectangle(), redo.rectangle()
            if not (undo.window_text() == "Отменить изменение" and
                    redo.window_text() == "Повторить изменение" and
                    ur.width() >= 160 and rr.width() >= 160 and
                    ur.height() > 0 and rr.height() > 0 and ur.bottom <= rr.top):
                raise RuntimeError(f"History actions do not have separate full-width rows at "
                                   f"{width}x{height}: undo={ur}, redo={rr}")
            history.Toggle()
            time.sleep(0.2)

        print("GUI history actions PASS: full-width non-overlapping rows at both window sizes")
        controls["DxfProjectSection"].iface_toggle.Toggle()
        time.sleep(0.5)
        field = by_id(window, "ProjectOrderBox")
        if field is None or not field.is_visible():
            raise RuntimeError("Project drawer does not reveal order field")
        rect = field.rectangle()
        sidebar = by_id(window, "DxfSidebarScroll")
        bars = [b.rectangle() for b in sidebar.descendants(control_type="ScrollBar")
                if b.is_visible() and b.rectangle().height() > b.rectangle().width() > 0]
        if len(bars) != 1 or rect.right >= bars[0].left:
            raise RuntimeError(f"Left scrollbar over content: field={rect}; scrollbar={bars}")
        def control(identity):
            for _ in range(25):
                current = by_id(window, identity)
                if current is not None:
                    return current
                time.sleep(0.2)
            raise RuntimeError(f"Cannot find {identity}")

        apply_table = next(b for b in window.descendants(control_type="Button")
                           if b.window_text() == "Применить размеры")
        control("TableWidthBox").iface_value.SetValue("3000")
        control("TableHeightBox").iface_value.SetValue("1500")
        apply_table.iface_invoke.Invoke()
        if (control("WorkspaceRulerXEnd").window_text() != "300" or
                control("WorkspaceRulerYEnd").window_text() != "150" or
                control("WorkspaceRulerUnits").window_text() != "X / Y, см"):
            raise RuntimeError("The 3000 × 1500 mm table did not display 300 × 150 cm")
        print("GUI workspace rulers PASS: the top and left rulers show 300 × 150 cm")
        control("SheetWidthBox").iface_value.SetValue("2000")
        apply_table.iface_invoke.Invoke()

        def apply_position(x, y):
            control("SheetPositionXBox").iface_value.SetValue(x)
            control("SheetPositionYBox").iface_value.SetValue(y)
            control("ApplySheetPosition").iface_invoke.Invoke()

        apply_position("125", "0")
        position = control("SheetPositionLabel")
        for _ in range(25):
            if position.window_text() == "Лист: X 125; Y 0 мм":
                break
            time.sleep(0.1)
        else:
            raise RuntimeError(f"Exact visual sheet position not accepted: {position.window_text()!r}")
        apply_position("1001", "0")
        time.sleep(0.35)
        if position.window_text() != "Лист: X 125; Y 0 мм":
            raise RuntimeError("Out-of-table move changed the last accepted visual sheet position")
        print("GUI sheet position PASS: exact offset accepted, out-of-table move refused")

        # Exercise actual mouse input on the synthetic workspace. Compare
        # solid picture regions, not the coordinate label alone.
        from PIL import Image, ImageChops
        from pywinauto import mouse

        def regions():
            screenshot = window.capture_as_image().convert("RGB")
            def area(rgb):
                channels = ImageChops.difference(
                    screenshot, Image.new("RGB", screenshot.size, rgb)).split()
                mask = ImageChops.lighter(ImageChops.lighter(channels[0], channels[1]),
                                          channels[2]).point(lambda v: 255 if v == 0 else 0)
                hit = mask.getbbox()
                if not hit:
                    raise RuntimeError(f"No rendered fill {rgb} in the test window")
                return hit
            return screenshot, area((29, 52, 77)), area((85, 122, 157))

        window.set_focus()
        image, sheet_before, parts_before = regions()
        left, top, right, bottom = sheet_before
        anchor = next(((x, y)
                       for y in range(bottom - 12, top + 8, -8)
                       for x in range(right - 12, left + 8, -8)
                       if image.getpixel((x, y)) == (29, 52, 77)), None)
        if anchor is None:
            raise RuntimeError("Cannot find free space on the test sheet")
        bounds = window.rectangle()
        start = (bounds.left + anchor[0], bounds.top + anchor[1])
        mouse.move(coords=start)
        mouse.press(coords=start)
        try:
            for pixels in (12, 24, 36, 48):
                end = (start[0] + pixels, start[1])
                mouse.move(coords=end)
                time.sleep(0.08)
        finally:
            mouse.release(coords=(start[0] + 48, start[1]))
        time.sleep(0.35)
        _, sheet_after, parts_after = regions()
        for name, before, after in (("sheet", sheet_before, sheet_after),
                                    ("parts", parts_before, parts_after)):
            expected = (48, 0, 48, 0)
            if any(abs(a - b - d) > 2 for a, b, d in zip(after, before, expected)):
                raise RuntimeError(f"Native mouse drag did not translate {name}: {before} → {after}")
        print("GUI sheet drag PASS: native mouse moves sheet and visible parts together")

        print("GUI sidebar PASS: compact defaults, separate status footer at both sizes, "
              "advanced drawer opens, scrollbar outside editable content")
    finally:
        if process.poll() is None:
            process.terminate()
            process.wait(timeout=5)
    verify_reopened_sheet_position(executable)


def verify_reopened_sheet_position(executable):
    """Reopen a synthetic JSON project through the real application startup."""
    import json
    from pathlib import Path
    from tempfile import TemporaryDirectory

    project = {
        "FormatVersion": 1, "Name": "Sheet position fixture",
        "Sheet": {"WidthMm": 2000, "HeightMm": 1000},
        "VirtualTable": {"WidthMm": 3000, "HeightMm": 1500},
        "Parts": [{"Name": "Test part", "WidthMm": 100, "HeightMm": 120, "Quantity": 2}],
        "Material": "Test", "ThicknessMm": 1,
        "ScreenSheetPosition": {"Xmm": 125, "Ymm": 80},
    }
    with TemporaryDirectory(prefix="cutpro-sheet-project-") as directory:
        path = Path(directory) / "screen-sheet.json"
        path.write_text(json.dumps(project), encoding="utf-8")
        original = path.read_bytes()
        process = subprocess.Popen([str(executable), "--open-project", str(path)],
                                   cwd=executable.parent)
        try:
            window = wait_main(process)
            by_id(window, "DxfProjectSection").iface_toggle.Toggle()
            for _ in range(25):
                label = by_id(window, "SheetPositionLabel")
                if label and label.window_text() == "Лист: X 125; Y 80 мм":
                    break
                time.sleep(0.2)
            else:
                raise RuntimeError("Reopened project did not restore the sheet offset")
            if path.read_bytes() != original:
                raise RuntimeError("Opening the project modified its input JSON")
            print("GUI sheet persistence PASS: reopen restores the exact preview offset")
        finally:
            if process.poll() is None:
                process.terminate()
                process.wait(timeout=5)

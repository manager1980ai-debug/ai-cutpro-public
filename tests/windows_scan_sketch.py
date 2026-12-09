"""Open a synthetic PNG using the native picker and build separate editable geometry."""
import hashlib
import pathlib
import os
import subprocess
import sys
import tempfile
import time

from PIL import Image, ImageDraw
from pywinauto import Desktop
import win32clipboard
from windows_sidebar import by_id, wait_main


def check(executable, source, bundled_ocr=False):
    if bundled_ocr:
        assert (executable.parent / "ocr/tesseract.exe").is_file()
        assert (executable.parent / "ocr/tessdata/eng.traineddata").is_file()
        for env in ("ProgramFiles", "ProgramFiles(x86)"):
            assert not (pathlib.Path(os.environ[env]) / "Tesseract-OCR/tesseract.exe").exists()
    before = hashlib.sha256(source.read_bytes()).digest()
    proc = subprocess.Popen([str(executable)], cwd=executable.parent)
    desktop = Desktop(backend="uia")

    def wait(find, label):
        deadline = time.monotonic() + 15
        while proc.poll() is None and time.monotonic() < deadline:
            item = find()
            if item:
                return item
            time.sleep(0.2)
        raise RuntimeError(f"Native scan review: missing {label}")

    def window(title):
        # Enumerate owned native HWNDs as well as root UIA elements; modal
        # Avalonia windows aren't always direct children of the UIA desktop.
        candidates = desktop.windows(process=proc.pid, visible_only=True)
        for w in Desktop(backend="win32").windows(process=proc.pid, visible_only=True):
            if w.window_text() == title:
                candidates.append(desktop.window(handle=w.handle).wrapper_object())
        return next((w for w in candidates if w.window_text() == title), None)

    def control(w, identity):
        return wait(lambda: by_id(w, identity), identity)

    def apply(w, identity):
        control(w, identity).iface_invoke.Invoke()

    try:
        main = wait_main(proc)
        main.set_focus()
        control(main, "OpenScanSketch").click_input()

        def filename():
            # IFileDialog can be an owned UIA child rather than a top-level
            # application window. Require both the app PID and its filename field.
            candidates = desktop.windows() + main.descendants(control_type="Window")
            for candidate in candidates:
                if (candidate.handle == main.handle or candidate.process_id() != proc.pid
                        or not candidate.is_visible()):
                    continue
                title = candidate.window_text()
                if (title not in ("Выбрать скан или фото эскиза", "Open", "Открыть")
                        and candidate.element_info.class_name != "#32770"):
                    continue
                edits = [field for field in candidate.descendants(control_type="Edit")
                         if field.is_visible() and field.is_enabled()]
                for identity in ("1148", "1001"):
                    for field in edits:
                        if field.element_info.automation_id == identity:
                            return candidate, field
            return None

        try:
            picker, file_name = wait(filename, "file picker with native filename field")
        except RuntimeError as err:
            labels = [t.window_text() for t in main.descendants(control_type="Text")]
            observed = [(w.window_text(), w.element_info.class_name) for w in
                        desktop.windows(process=proc.pid) + main.descendants(control_type="Window")]
            raise RuntimeError(f"{err}; windows={observed!r}; status={labels[-12:]!r}") from err
        # Navigate to the synthetic fixture's folder and open the actual
        # list item rather than submitting a path via the filename edit's
        # autocomplete control (which can intercept both Enter and Open).
        picker.set_focus()
        picker.type_keys("%d", set_foreground=True)
        win32clipboard.OpenClipboard()
        try:
            win32clipboard.EmptyClipboard()
            win32clipboard.SetClipboardText(str(source.parent), win32clipboard.CF_UNICODETEXT)
        finally:
            win32clipboard.CloseClipboard()
        picker.type_keys("^a^v{ENTER}", set_foreground=False, pause=0.15)

        def scan_item():
            return next((item for item in picker.descendants(control_type="ListItem")
                         if item.is_visible()
                         and item.window_text() in (source.name, source.stem)), None)

        try:
            wait(scan_item, "scan file in the native folder view").double_click_input()
        except RuntimeError as err:
            visible = [(item.element_info.control_type, item.window_text())
                       for item in picker.descendants()
                       if item.is_visible() and item.window_text()]
            raise RuntimeError(f"{err}; picker={visible[-35:]!r}") from err
        try:
            review = wait(lambda: window("AI CutPro | Размеры со скана"), "scan size review")
        except RuntimeError as err:
            labels = [t.window_text() for t in main.descendants(control_type="Text")]
            observed = [(w.window_text(), w.element_info.class_name) for w in
                        Desktop(backend="win32").windows(process=proc.pid)]
            statuses = [s for s in labels if "скан" in s.lower() or "scan" in s.lower()]
            raise RuntimeError(f"{err}; windows={observed!r}; status={statuses[-12:]!r}") from err
        wait(lambda: any(t.window_text() == source.name
                         for t in review.descendants(control_type="Text")), "the selected scan name")
        apply(review, "ScanBuildDrawing")
        wait(lambda: "Сначала сверьте" in control(review, "ScanValidationMessage").window_text(),
             "explicit confirmation refusal")
        control(review, "ScanPlateWidth").iface_value.SetValue("150")
        control(review, "ScanPlateHeight").iface_value.SetValue("100")
        # The full page contains two competing views. Select just the left one
        # through actual mouse input, then confirm the other one is ignored.
        from PIL import ImageChops
        from pywinauto import mouse
        status = control(review, "ScanSelectionStatus")
        wait(lambda: "Весь лист: уверенной подсказки нет" in status.window_text(),
             "ambiguous whole-page detection")
        review.set_focus()
        screenshot = review.capture_as_image().convert("RGB")
        diffs = ImageChops.difference(screenshot, Image.new("RGB", screenshot.size,
                                                             (241, 243, 247))).split()
        mask = ImageChops.lighter(ImageChops.lighter(diffs[0], diffs[1]), diffs[2]).point(
            lambda v: 255 if v == 0 else 0)
        bounds = mask.getbbox()
        if not bounds:
            raise RuntimeError("Cannot locate the synthetic image color on screen")
        x0, y0, x1, y1 = bounds
        window_rect = review.rectangle()

        def move_point(x, y):
            return (window_rect.left + x0 + round(x * (x1 - x0)),
                    window_rect.top + y0 + round(y * (y1 - y0)))

        def select(left, top, right, bottom):
            start, finish = move_point(left, top), move_point(right, bottom)
            mouse.move(coords=start)
            mouse.press(coords=start)
            try:
                mouse.move(coords=finish)
                time.sleep(0.15)
            finally:
                mouse.release(coords=finish)

        if bundled_ocr:
            # Reuse the printed label already validated against the exact same
            # production reader. Select comfortably inside the white margin.
            select(427 / 760, 241 / 350, 623 / 760, 328 / 350)
            wait(lambda: control(review, "ScanReadNumber").is_enabled(), "OCR enabled for the mouse selection")
            apply(review, "ScanReadNumber")
            read_status = control(review, "ScanReadNumberStatus")
            try:
                wait(lambda: any(f"Предложено: {n} мм" in read_status.window_text()
                                 for n in ("125.5", "125,5")), "printed width read by bundled OCR")
            except RuntimeError as err:
                raise RuntimeError(f"{err}; OCR status={read_status.window_text()!r}; "
                                   f"selection status={status.window_text()!r}; image bounds={bounds!r}") from err
            width = control(review, "ScanPlateWidth")
            if width.iface_value.CurrentValue != "150":
                raise RuntimeError("OCR changed width before the user requested it")
            apply(review, "ScanApplyReadWidth")
            wait(lambda: width.iface_value.CurrentValue.replace(",", ".") == "125.5",
                 "explicitly applied printed width")
            width.iface_value.SetValue("150")
            print("GUI bundled scan OCR PASS: printed width read from the installed ZIP and applied only on request")
        select(0.02, 0.04, 0.48, 0.96)
        wait(lambda: "Выбранная область: возможных отверстий 1" in status.window_text(),
             "one hole in the selected left view")
        print("GUI scan region PASS: mouse isolates one view on a two-view scan")
        apply(review, "ScanSuggestHoles")
        for identity, expected in (("ScanHoleX", 40), ("ScanHoleY", 30), ("ScanHoleDiameter", 8)):
            actual = control(review, identity).iface_value.CurrentValue
            if abs(float(actual.replace(",", ".")) - expected) > 0.5:
                raise RuntimeError(f"Unexpected suggested {identity}: {actual!r}")
        control(review, "ScanHoleDiameter").iface_value.SetValue("10")
        apply(review, "ScanBuildDrawing")
        wait(lambda: "Сначала сверьте" in control(review, "ScanValidationMessage").window_text(),
             "suggested dimensions still require explicit confirmation")
        print("GUI scan suggestions PASS: scaled hole is editable and needs confirmation")
        time.sleep(0.3)
        control(review, "ScanConfirmValues").iface_toggle.Toggle()
        apply(review, "ScanBuildDrawing")
        editor = wait(lambda: window("AI CutPro | Чертёж по скану"), "separate drawing editor")
        wait(lambda: any("2D-чертёж по подтверждённым размерам" in t.window_text()
                         for t in editor.descendants(control_type="Text")), "generated geometry")
        if editor.handle == main.handle or hashlib.sha256(source.read_bytes()).digest() != before:
            raise RuntimeError("The original scan or source editor was replaced")
        print("GUI scan review PASS: native PNG picker, explicit confirmation, separate 2D editor, original unchanged")
    finally:
        if proc.poll() is None:
            proc.terminate()
            proc.wait(timeout=5)


if __name__ == "__main__":
    with tempfile.TemporaryDirectory(prefix="cutpro-scan-") as temp:
        path = pathlib.Path(temp) / "plate-scan.png"
        bundled = "--bundled-ocr" in sys.argv[2:]
        image = Image.new("RGB", (760, 350 if bundled else 260), (241, 243, 247))
        draw = ImageDraw.Draw(image)
        draw.rectangle((40, 30, 340, 230), outline="black", width=2)
        draw.ellipse((112, 162, 128, 178), outline="black", width=2)
        draw.text((170, 239), "150", fill="black")
        draw.text((10, 112), "100", fill="black")
        draw.text((138, 155), "D8", fill="black")
        draw.rectangle((420, 30, 720, 230), outline="black", width=2)
        draw.ellipse((502, 150, 518, 166), outline="black", width=2)
        draw.ellipse((602, 100, 626, 124), outline="black", width=2)
        if bundled:
            fixture = pathlib.Path(__file__).parent / "AICutPro.ScanNumber.Checks/printed-sizes.png"
            with Image.open(fixture) as printed:
                image.paste(printed.crop((0, 0, 198, 94)), (426, 238))
        image.save(path)
        check(pathlib.Path(sys.argv[1]).resolve(strict=True), path, bundled)

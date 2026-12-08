"""Drive real mouse clicks and drags on an offline DXF."""
import ctypes
import pathlib
import subprocess
import sys
import tempfile
import time

from pywinauto import Desktop, mouse

from windows_sidebar import by_id, wait_main


def make_fixture(path):
    sizes = [
        ("LINE", (0, 0), (200, 0)), ("LINE", (200, 0), (200, 100)),
        ("LINE", (200, 100), (0, 100)), ("LINE", (0, 100), (0, 0)),
        ("CIRCLE", (50, 60), 10), ("CIRCLE", (145, 40), 12),
    ]
    tags = [(0, "SECTION"), (2, "HEADER"), (9, "$ACADVER"), (1, "AC1027"),
            (9, "$INSUNITS"), (70, 4), (0, "ENDSEC"), (0, "SECTION"), (2, "ENTITIES")]
    for kind, (x, y), other in sizes:
        tags.extend([(0, kind), (8, "OUTLINE" if kind == "LINE" else "HOLES"),
                     (10, x + 300), (20, y + 200), (30, 0)])
        if kind == "LINE":
            tags.extend([(11, other[0] + 300), (21, other[1] + 200), (31, 0)])
        else:
            tags.append((40, other))
    tags.extend([(0, "ENDSEC"), (0, "EOF")])
    data = "".join(f"{key}\n{value}\n" for key, value in tags).encode("ascii")
    path.write_bytes(data)
    return data


def test(executable, source, original):
    proc = subprocess.Popen([str(executable), "--open-dxf", str(source)], cwd=executable.parent)
    try:
        window = wait_main(proc)
        Desktop(backend="win32").window(handle=window.handle).move_window(
            x=0, y=0, width=1000, height=690, repaint=True)
        window.set_focus()

        def wait(action, label):
            for _ in range(55):
                result = action()
                if result:
                    return result
                if proc.poll() is not None:
                    break
                time.sleep(0.2)
            raise RuntimeError(f"Native hole selection: missing {label}")

        def status(fragment):
            return wait(lambda: any(fragment in e.window_text()
                                    for e in window.descendants(control_type="Text")), fragment)

        def field(identity):
            return wait(lambda: by_id(window, identity), identity)

        def values():
            return tuple(float(field(name).iface_value.CurrentValue.replace(",", "."))
                         for name in ("HoleCenterXBox", "HoleCenterYBox", "HoleDiameterBox"))

        def canvas():
            # Locate the large solid drawing surface, not thin anti-aliased
            # outline strokes. It is the only panel with this background.
            surface = (11, 30, 49)
            rgb = window.capture_as_image().convert("RGB")
            rows = [0] * rgb.height
            cols = [0] * rgb.width
            pixels = rgb.get_flattened_data() if hasattr(rgb, "get_flattened_data") else rgb.getdata()
            for i, pixel in enumerate(pixels):
                if pixel == surface:
                    y, x = divmod(i, rgb.width)
                    rows[y] += 1
                    cols[x] += 1
            if max(rows, default=0) < 150 or max(cols, default=0) < 100:
                return None
            xs = [i for i, n in enumerate(cols) if n >= max(cols) * 0.8]
            ys = [i for i, n in enumerate(rows) if n >= max(rows) * 0.8]
            if len(xs) < 150 or len(ys) < 100:
                return None
            width, height = xs[-1] - xs[0] + 1, ys[-1] - ys[0] + 1
            if len(xs) < width * 0.9 or len(ys) < height * 0.9:
                return None
            rect = window.rectangle()
            return rect.left + xs[0], rect.top + ys[0], width, height

        def locate(x, y):
            left, top, width, height = wait(canvas, "visible DXF drawing surface")
            dpi = ctypes.windll.user32.GetDpiForWindow(ctypes.c_void_p(window.handle))
            if not dpi:
                raise RuntimeError("Could not read the DXF window DPI")
            inset = 14 * dpi / 96
            scale = min((width - 2 * inset) / 200, (height - 2 * inset) / 100)
            px, py = round(left + inset + x * scale), round(top + inset + (100 - y) * scale)
            return px, py

        def pick(x, y):
            mouse.click(coords=locate(x, y))

        def drag(start, end):
            x0, y0 = locate(*start)
            x1, y1 = locate(*end)
            mouse.move(coords=(x0, y0))
            mouse.press(coords=(x0, y0))
            try:
                for step in range(1, 7):
                    mouse.move(coords=(round(x0 + (x1 - x0) * step / 6),
                                       round(y0 + (y1 - y0) * step / 6)))
                    time.sleep(0.06)
            finally:
                mouse.release(coords=(x1, y1))

        def button(text):
            return wait(lambda: next((b for b in window.descendants(control_type="Button")
                                      if b.window_text() == text), None), text)

        status("Аналитическая вложенность: 3 контур(ов)")
        pick(100, 70)
        status("Выбрана деталь: 200 × 100 мм")
        status("Отверстий и вырезов: 2")
        status("Круглые: Ø20 мм (1), Ø24 мм (1)")
        pick(145, 40)
        status("Круглое отверстие: Ø 24 мм")
        status("Центр от метки 0 детали, мм")
        wait(lambda: values() == (145, 40, 24), "second hole values")
        field("HoleDiameterBox").iface_value.SetValue("30")
        field("HoleCenterXBox").iface_value.SetValue("150")
        field("HoleCenterYBox").iface_value.SetValue("45")
        button("Изменить круглое отверстие (предпросмотр)").iface_invoke.Invoke()
        status("Круглое отверстие: Ø 30 мм")
        wait(lambda: values() == (150, 45, 30), "edited second hole")
        pick(50, 60)
        status("Круглое отверстие: Ø 20 мм")
        wait(lambda: values() == (50, 60, 20), "untouched first hole")
        drawer = field("DxfTransformSection").iface_toggle
        if drawer.CurrentToggleState == 0:
            drawer.Toggle()
        field("DxfUndoHistoryButton").iface_invoke.Invoke()
        status("Изменение отменено.")
        pick(145, 40)
        status("Круглое отверстие: Ø 24 мм")
        wait(lambda: values() == (145, 40, 24), "restored second hole after Undo")
        drag((147, 42), (167, 57))  # Off-center grab must not snap the center to the cursor.
        status("Отверстие перемещено:")
        wait(lambda: abs(values()[0] - 165) < 1 and abs(values()[1] - 55) < 1
             and values()[2] == 24, "dragged center and unchanged diameter")
        drag((165, 55), (198, 55))
        status("Изменение отверстия отклонено")
        wait(lambda: abs(values()[0] - 165) < 1 and abs(values()[1] - 55) < 1
             and values()[2] == 24, "last valid center after rejected drag")
        pick(50, 60)
        wait(lambda: values() == (50, 60, 20), "neighbor after successful and rejected drags")
        field("DxfUndoHistoryButton").iface_invoke.Invoke()
        status("Изменение отменено.")
        pick(145, 40)
        wait(lambda: values() == (145, 40, 24), "one Undo restores the original hole")
        if source.read_bytes() != original:
            raise RuntimeError("The test mutated its original input")
        print("GUI part inspection PASS: click shows exact dimensions and two hole diameters")
        print("GUI circle selection PASS: click, numeric edit, drag, rejection, untouched neighbor, Undo")
    finally:
        if proc.poll() is None:
            proc.terminate()
            proc.wait(timeout=5)


if __name__ == "__main__":
    with tempfile.TemporaryDirectory(prefix="cutpro-circle-") as temp:
        fixture = pathlib.Path(temp) / "two-holes.dxf"
        test(pathlib.Path(sys.argv[1]).resolve(strict=True), fixture, make_fixture(fixture))

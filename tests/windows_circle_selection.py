"""Drive a real mouse click on an off-line DXF, not the legacy circle index."""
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
                     (10, x), (20, y), (30, 0)])
        if kind == "LINE":
            tags.extend([(11, other[0]), (21, other[1]), (31, 0)])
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
            x=0, y=0, width=1100, height=740, repaint=True)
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

        def bounds():
            # The DXF outline is drawn with this stroke. No pixel coordinates
            # depend on screen resolution, platform scaling or sidebar width.
            rgb = window.capture_as_image().convert("RGB")
            pixels = [(i % rgb.width, i // rgb.width)
                      for i, (r, g, b) in enumerate(rgb.getdata())
                      if 109 <= r <= 120 and 200 <= g <= 214 and b >= 245]
            if len(pixels) < 250:
                return None
            # Look only inside the canvas strip, excluding both side panels.
            pixels = [(x, y) for x, y in pixels if rgb.width * 0.245 < x < rgb.width * 0.765]
            if len(pixels) < 250:
                return None
            xs, ys = zip(*pixels)
            left, right, top, bottom = min(xs), max(xs), min(ys), max(ys)
            width, height = right - left, bottom - top
            if width < 150 or height < 75 or not 1.94 < width / height < 2.06:
                return None
            rect = window.rectangle()
            return rect.left + left, rect.top + top, width, height

        def pick(x, y):
            left, top, width, height = wait(bounds, "visible 200 x 100 DXF outline")
            mouse.click(coords=(round(left + width * x / 200),
                                round(top + height * (1 - y / 100))))

        def button(text):
            return wait(lambda: next((b for b in window.descendants(control_type="Button")
                                      if b.window_text() == text), None), text)

        status("Аналитическая вложенность: 3 контур(ов)")
        pick(145, 40)
        status("Круглое отверстие: Ø 24 мм")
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
        if source.read_bytes() != original:
            raise RuntimeError("The test mutated its original input")
        print("GUI circle selection PASS: click correct hole, numeric edit, untouched neighbor, Undo")
    finally:
        if proc.poll() is None:
            proc.terminate()
            proc.wait(timeout=5)


if __name__ == "__main__":
    with tempfile.TemporaryDirectory(prefix="cutpro-circle-") as temp:
        fixture = pathlib.Path(temp) / "two-holes.dxf"
        test(pathlib.Path(sys.argv[1]).resolve(strict=True), fixture, make_fixture(fixture))

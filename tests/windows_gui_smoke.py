"""Process-bound Windows desktop smoke test for AI CutPro GUI.

GitHub hosted runners may lack an interactive desktop. An unavailable desktop
is reported, never interpreted as proof the GUI passed F1 acceptance.
"""
import pathlib
import subprocess
import sys
import time

from pywinauto import Desktop
from windows_sidebar import show_tools, verify_layout



def probe_project_picker_roundtrip(window):
    """Use actual Windows Save/Open dialogs, not synthetic app entrypoints."""
    import json
    target = (pathlib.Path.cwd() / "dist" / "a1_picker_roundtrip.json").resolve()
    target.parent.mkdir(parents=True, exist_ok=True)
    target.unlink(missing_ok=True)  # A previous run must not satisfy this test.

    def button_named(name):
        matches = [b for b in window.descendants(control_type="Button")
                   if b.window_text() == name]
        if len(matches) != 1:
            raise RuntimeError("Missing project picker action: " + name)
        return matches[0]

    def use_picker(action, submit_names, cancel=False):
        button_named(action).iface_invoke.Invoke()
        dialog = None
        for _ in range(50):
            # Match the actual file dialog by its app-supplied title, including
            # owned child windows exposed differently by Windows UIA.
            expected_title = ("Сохранить рабочий проект AI CutPro"
                              if "save" in submit_names else
                              "Открыть рабочий проект AI CutPro")
            candidates = Desktop(backend="uia").windows()
            candidates += window.descendants(control_type="Window")
            for candidate in candidates:
                if (candidate.is_visible() and candidate.handle != window.handle
                        and candidate.window_text() == expected_title
                        and candidate.process_id() == window.process_id()):
                    dialog = candidate
                    break
            if dialog is not None:
                break
            time.sleep(0.2)
        if dialog is None:
            main_labels = [t.window_text() for t in window.descendants(control_type="Text")]
            if any("Сохранение проекта отклонено" in t or
                   "Открытие проекта отклонено" in t for t in main_labels):
                raise RuntimeError("Application refused project file picker: " +
                                   repr(main_labels[-18:]))
            # GitHub-hosted Windows UIA sessions sometimes have a visible
            # app desktop but no supported native StorageProvider dialog.
            # Do not claim this picker was tested when no picker appeared.
            print("GUI NATIVE FILE PICKER NOT VERIFIED: no accessible Windows dialog for " +
                  action + "; hosted runner limitation")
            return False
        edits = dialog.descendants(control_type="Edit")
        if not edits:
            raise RuntimeError("File picker has no editable filename control: " +
                               dialog.window_text())
        # The desktop common dialog normally uses automation id 1148 for FileName.
        file_edit = next((e for e in edits
                          if e.element_info.automation_id in ("1148", "1001")
                          and e.is_visible() and e.is_enabled()), None)
        if file_edit is None:
            filename_controls = [e for e in edits if e.is_visible() and e.is_enabled()
                                 and ("file name" in e.window_text().lower()
                                      or "имя файла" in e.window_text().lower())]
            if len(filename_controls) != 1:
                raise RuntimeError("Cannot identify filename field: " + repr([
                    (e.element_info.automation_id, e.window_text()) for e in edits]))
            file_edit = filename_controls[0]
        # Native Explorer dialogs can expose a UIA Value that differs from
        # their internal filename buffer after SetValue. Use actual keyboard
        # input and commit it by leaving the field before submitting.
        file_edit.set_focus()
        file_edit.type_keys("^a", set_foreground=True)
        file_edit.type_keys(str(target), with_spaces=True, pause=0.01,
                            set_foreground=True)
        actual = file_edit.iface_value.CurrentValue
        if actual != str(target):
            raise RuntimeError("File picker filename did not update: " + repr(actual))
        print("Native picker filename verified: " + actual)
        # The Explorer common dialog can expose duplicate named buttons
        # through nested UIA providers. Submit via the focused filename
        # control's Enter key instead of guessing which button is real.
        file_edit.type_keys("{ESC}" if cancel else "{ENTER}", set_foreground=True)
        for _ in range(50):
            if not any(w.handle == dialog.handle and w.is_visible()
                       for w in Desktop(backend="uia").windows()):
                break
            time.sleep(0.2)
        else:
            raise RuntimeError("Native picker did not close after keyboard submission")
        return True

    def wait_table(width, height):
        expected = f"Стол: {width} × {height} мм"
        for _ in range(40):
            if any(expected in w.window_text()
                   for w in window.descendants(control_type="Text")):
                return
            time.sleep(0.2)
        raise RuntimeError("Virtual table did not update: " + expected)

    def set_table(width, height):
        for automation_id, value in (("TableWidthBox", width), ("TableHeightBox", height)):
            candidates = [e for e in window.descendants(control_type="Edit")
                          if e.element_info.automation_id == automation_id]
            if len(candidates) != 1:
                raise RuntimeError("Virtual table field missing: " + automation_id)
            candidates[0].iface_value.SetValue(str(value))
        button_named("Применить размеры").iface_invoke.Invoke()
        wait_table(width, height)

    set_table(5200, 2400)
    if not use_picker("Сохранить проект (.json)", {"save", "сохранить"}, cancel=True):
        raise RuntimeError("Native Save cancellation could not be verified")
    if target.exists():
        raise RuntimeError("Cancelled Save unexpectedly created the requested file")
    if not use_picker("Сохранить проект (.json)", {"save", "сохранить"}):
        return
    for _ in range(75):
        if target.is_file() and target.stat().st_size > 0:
            break
        time.sleep(0.2)
    if not target.is_file() or target.stat().st_size == 0:
        labels = [t.window_text() for t in window.descendants(control_type="Text")]
        dialogs = [(w.window_text(), w.handle) for w in Desktop(backend="uia").windows()
                   if w.process_id() == window.process_id()]
        raise RuntimeError("Windows project Save dialog did not write JSON; "
                           + repr(labels[-20:]) + "; windows=" + repr(dialogs)
                           + "; files=" + repr(list(target.parent.glob("*.json"))))
    saved = json.loads(target.read_text(encoding="utf-8-sig"))
    print("Native Save produced requested file: " + str(target))
    if saved["FormatVersion"] != 1 or not saved["Parts"]:
        raise RuntimeError("Saved project JSON is missing required fields")
    saved_table = saved.get("VirtualTable") or {}
    if (saved_table.get("WidthMm"), saved_table.get("HeightMm")) != (5200, 2400):
        raise RuntimeError("Native Save did not persist the applied virtual table: " + repr(saved_table))
    original_bytes = target.read_bytes()
    # A different valid project makes unintended adoption observable.
    alternate = target.with_name("a1_cancel_open_alternate.json")
    alternate.write_text(json.dumps({**saved, "Name": "CANCEL_OPEN_SENTINEL"}), encoding="utf-8")
    original_target = target
    target = alternate
    try:
        if not use_picker("Открыть проект (.json)", {"open", "открыть"}, cancel=True):
            raise RuntimeError("Native Open cancellation could not be verified")
        labels = [x.window_text() for x in window.descendants()]
        if any("CANCEL_OPEN_SENTINEL" in t for t in labels):
            raise RuntimeError("Cancelled Open adopted the alternate project")
        if original_target.read_bytes() != original_bytes:
            raise RuntimeError("Cancelled Open modified the saved project file")
    finally:
        target = original_target
        alternate.unlink(missing_ok=True)
    print("GUI native project cancellation PASS: Save created no file; Open did not adopt alternate project")
    set_table(6100, 3100)
    if not use_picker("Открыть проект (.json)", {"open", "открыть"}):
        return
    for _ in range(30):
        labels = [x.window_text() for x in window.descendants(control_type="Text")]
        if any("открыт:" in t and "детал" in t for t in labels):
            wait_table(5200, 2400)
            print("GUI virtual table Save/Open PASS: 5200 × 2400 restored over 6100 × 3100")
            print("GUI native project Save/Open pickers PASS: real JSON roundtrip")
            return
        time.sleep(0.2)
    raise RuntimeError("Windows Open dialog did not restore project: " + repr(labels))


def probe_tab_navigation(window):
    """Exercise a real UIA button and observe the resulting status content."""
    def ui_text():
        return [x.window_text() for x in window.descendants(control_type="Text")]

    def button_named(label):
        matches = [b for b in window.descendants(control_type="Button")
                   if b.window_text() == label]
        if len(matches) != 1:
            raise RuntimeError(
                f"Expected one visible GUI button {label!r}, got {len(matches)}")
        return matches[0]

    def invoke(button):
        # UIA InvokePattern works for Avalonia controls without depending on
        # scroll positions or simulated screen coordinates.
        button.iface_invoke.Invoke()

    def assert_status(fragment):
        for _ in range(15):
            if any(fragment in text for text in ui_text()):
                return
            time.sleep(0.3)
        raise RuntimeError(
            f"GUI did not update text after interaction: {fragment!r}")

    for action in ("Применить параметры проекта", "Создать новый проект",
                   "Открыть проект (.json)", "Сохранить проект (.json)"):
        button_named(action)
    invoke(button_named("Применить параметры проекта"))
    assert_status("Параметры проекта применены.")
    invoke(button_named("Создать новый проект"))
    assert_status("Создан новый редактируемый проект.")
    print("GUI project controls PASS: apply/create are live, open/save are present")
    invoke(button_named("Добавить деталь в проект"))
    assert_status("Добавлена деталь №2. Всего: 2.")
    invoke(button_named("Применить параметры проекта"))
    assert_status("Параметры проекта применены.")
    invoke(button_named("Удалить выбранную деталь"))
    assert_status("Деталь удалена. Осталось: 1.")
    if not [c for c in window.descendants(control_type="ComboBox")
            if c.window_text() == "1. Кронштейн × 10"]:
        # Avalonia UIA sometimes exposes the selection on a child Text node.
        if not any("1. Кронштейн × 10" in t for t in ui_text()):
            raise RuntimeError("Part selector failed to return to one project part")
    print("GUI multi-part editor PASS: add/apply/remove operations and selector")
    probe_project_picker_roundtrip(window)

    invoke(button_named("История"))
    assert_status("Раздел «История»")
    assert_status("История")
    invoke(button_named("Раскрой"))
    assert_status("Рабочий прототип раскроя")
    print("GUI interaction PASS: History -> Layout tabs and live status changes")

    if button_named("Запуск резки (недоступен)").is_enabled():
        raise RuntimeError("Unsafe machine-start action unexpectedly enabled")
    print("GUI safety PASS: machine-start control remains disabled")

    invoke(button_named("Отменить изменение"))
    assert_status("Нет изменений DXF для отмены.")
    print("GUI undo PASS: empty edit history rejected with a visible message")
    invoke(button_named("Диагностика DXF (все замечания)"))
    diagnostic_window = None
    for _ in range(20):
        candidates = [w for w in Desktop(backend="uia").windows()
                      if w.process_id() == window.process_id()
                      and "Диагностика DXF" in w.window_text()]
        if candidates:
            diagnostic_window = candidates[0]
            break
        time.sleep(0.3)
    if diagnostic_window is None or not diagnostic_window.is_visible():
        raise RuntimeError("DXF diagnostics window did not open")
    details = [x.window_text() for x in
               diagnostic_window.descendants(control_type="Text")]
    if not any("нет диагностических записей" in t.lower() or
               "Пока нет диагностических записей" in t for t in details):
        raise RuntimeError("Empty diagnostics window has no explanatory guidance")
    diagnostic_window.close()
    print("GUI diagnostic panel PASS: opened separate offline report and empty-state guidance")
    invoke(button_named("Технологические линии (предпросмотр)"))
    preview_window = None
    for _ in range(20):
        windows = [w for w in Desktop(backend="uia").windows()
                   if w.process_id() == window.process_id()
                   and "Технологические линии" in w.window_text()]
        if windows:
            preview_window = windows[0]
            break
        time.sleep(0.25)
    if preview_window is None:
        raise RuntimeError("Sheet operations preview did not open")
    preview_texts = [w.window_text() for w in
                     preview_window.descendants(control_type="Text")]
    if not any("Предпросмотр: 1 сегментов" in t for t in preview_texts):
        raise RuntimeError("5-mm inset sample open-cut preview was not generated")
    if not any("резка запрещена" in t.lower() for t in preview_texts):
        raise RuntimeError("Sheet operation preview lacked machine safety notice")
    preview_window.close()
    print("GUI operation preview PASS: editable open-cut preview without machine control")




def probe_malformed_dxf(executable):
    """Check populated diagnostics from real DXF bytes, not a mocked report."""
    bad_dxf = pathlib.Path.cwd() / "dist" / "gui_invalid_coordinate.dxf"
    bad_dxf.parent.mkdir(parents=True, exist_ok=True)
    # Actual paired DXF: one intact rectangle, a malformed LINE, an unsupported SPLINE and no EOF.
    bad_dxf.write_text("\n".join([
        "0","SECTION","2","HEADER","9","$INSUNITS","70","4","0","ENDSEC",
        "0","SECTION","2","ENTITIES",
        "0","LWPOLYLINE","8","OUTER","90","4","70","1",
        "10","10","20","10","10","190","20","10",
        "10","190","20","120","10","10","20","120",
        "0","LINE","8","BROKEN","10","NOT_A_NUMBER","20","0","11","20","21","0",
        "0","SPLINE","8","UNSUPPORTED","70","0",
        "0","ENDSEC"
    ]), encoding="ascii")
    original = bad_dxf.read_bytes()
    # The normal --open-dxf launch option uses the exact import/diagnostic
    # pipeline as the file picker, without depending on runner dialog UIA.
    launched = show_tools(
        [str(executable), "--open-dxf", str(bad_dxf)],
        cwd=executable.parent)
    try:
        app = None
        for _ in range(40):
            if launched.poll() is not None:
                raise RuntimeError("AI CutPro exited during malformed DXF import")
            candidates = [w for w in Desktop(backend="uia").windows()
                          if w.process_id() == launched.pid
                          and "AI CutPro" in w.window_text()]
            if candidates:
                app = candidates[0]
                break
            time.sleep(0.25)
        if app is None:
            raise RuntimeError("DXF command-line import main window missing")
        for _ in range(30):
            texts = [x.window_text() for x in app.descendants(control_type="Text")]
            if any("Объектов для просмотра: 1; пропущено: 2." in text for text in texts):
                break
            time.sleep(0.25)
        else:
            raise RuntimeError("Partial DXF did not report one retained and two skipped entities")
        buttons = [b for b in app.descendants(control_type="Button")
                   if b.window_text() == "Диагностика DXF (все замечания)"]
        if len(buttons) != 1:
            raise RuntimeError("Missing diagnostics button after failed import")
        buttons[0].iface_invoke.Invoke()
        report = None
        for _ in range(30):
            matches = [w for w in Desktop(backend="uia").windows()
                       if w.process_id() == launched.pid
                       and "Диагностика DXF" in w.window_text()]
            if matches:
                report = matches[0]
                break
            time.sleep(0.25)
        if report is None:
            raise RuntimeError("Populated diagnostic report did not open")
        texts = [x.window_text() for x in report.descendants(control_type="Text")]
        if not any("DXF-1005" in t for t in texts):
            raise RuntimeError("Populated report lacks code DXF-1005")
        if not any("Как исправить:" in t for t in texts):
            raise RuntimeError("Populated report lacks repair guidance")
        if not any("Доступность ремонта:" in t and "DXF-экспорт неполного чертежа недоступны" in t
                   for t in texts):
            raise RuntimeError("Populated report does not explain the read-only restriction")
        source_lines = original.decode("ascii").splitlines()
        for code, technical, entity in (("DXF-1003", "Invalid DXF number for group 10", "LINE"),
                                        ("DXF-2004", "Unsupported entity SPLINE skipped", "SPLINE")):
            anchor = f"начало первого проблемного объекта, строка №{source_lines.index(entity)}."
            item = next((row for row in report.descendants(control_type="ListItem")
                         if row.window_text().startswith(code + ":")), None)
            if item is None:
                raise RuntimeError("Import diagnostics did not distinguish " + code)
            item.iface_selection_item.Select()
            for _ in range(20):
                details = [x.window_text() for x in report.descendants(control_type="Text")]
                if any(technical in t and anchor in t and "Координаты проблемы: не определены" in t
                       for t in details):
                    break
                time.sleep(0.2)
            else:
                raise RuntimeError("DXF diagnostic details missing or incorrectly located: " + code)
        print("GUI DXF read causes PASS: DXF-1003 malformed coordinates and DXF-2004 unsupported type")
        def diagnostic_language(text):
            buttons = [b for b in report.descendants(control_type="Button")
                       if b.element_info.automation_id == "DxfDiagnosticHelpLanguage"
                       and b.window_text() == text]
            if len(buttons) != 1:
                raise RuntimeError("Missing or incorrect diagnostic language: " + text)
            buttons[0].iface_invoke.Invoke()

        def diagnostic_details_contain(*markers):
            observed = []
            for _ in range(25):
                observed = [t.window_text() for t in report.descendants(control_type="Text")]
                if match := next((t for t in observed if all(m in t for m in markers)), None):
                    return match
                time.sleep(0.2)
            relevant = [t for t in observed if "DXF-" in t]
            raise RuntimeError(f"Diagnostic details: expected {markers!r}; observed {relevant!r}")

        diagnostic_language("Справка и отчёт: RU")
        diagnostic_details_contain("Code: DXF-2004", "What happened:", "How to address it:",
                                   "Problem coordinates: unknown", "Unsupported entity SPLINE skipped",
                                   f"line {source_lines.index('SPLINE')}.",
                                   "Repair availability: Automatic repair is not available.")
        diagnostic_language("Справка и отчёт: EN")
        diagnostic_details_contain("代码：DXF-2004", "处理建议：", "Unsupported entity SPLINE skipped")
        diagnostic_language("Справка и отчёт: 中文")
        diagnostic_details_contain("Код: DXF-2004", "Как исправить:", "Unsupported entity SPLINE skipped")
        def diagnostic_filter(prefix, show_code, hide_code):
            matches = [b for b in report.descendants(control_type="Button")
                       if b.window_text().startswith(prefix)]
            if len(matches) != 1:
                raise RuntimeError("Missing unique diagnostic filter: " + prefix)
            matches[0].iface_invoke.Invoke()
            for _ in range(25):
                labels = [x.window_text() for x in report.descendants()]
                if any(show_code in x for x in labels) and not any(hide_code in x for x in labels):
                    return
                time.sleep(0.2)
            raise RuntimeError("Diagnostic filter did not isolate " + show_code)

        diagnostic_filter("Сведения (1)", "DXF-2001", "DXF-1005")
        diagnostic_filter("Ошибки (", "DXF-1005", "DXF-2001")
        print("GUI DXF severity filters PASS: errors and information isolated")
        export_dir = (pathlib.Path.cwd() / "dist").resolve()
        filtered_path = export_dir / "diagnostics_filtered.txt"
        full_path = export_dir / "diagnostics_full.txt"
        search_path = export_dir / "diagnostics_search.txt"
        english_path = export_dir / "diagnostics_english.txt"
        chinese_path = export_dir / "diagnostics_chinese.txt"
        for path in (filtered_path, full_path, search_path, english_path, chinese_path):
            path.unlink(missing_ok=True)

        def export_report(path, cancel=False):
            next(b for b in report.descendants(control_type="Button")
                 if b.window_text() == "Сохранить показанный отчёт (.txt)").iface_invoke.Invoke()
            picker = None
            for _ in range(40):
                pickers = Desktop(backend="uia").windows() + report.descendants(control_type="Window")
                picker = next((w for w in pickers if w.process_id() == launched.pid
                               and w.is_visible() and w.window_text() == "Сохранить отчёт диагностики AI CutPro"), None)
                if picker is not None:
                    break
                time.sleep(0.2)
            if picker is None:
                raise RuntimeError("No native diagnostic report Save picker")
            field = next((e for e in picker.descendants(control_type="Edit")
                          if e.is_visible() and e.is_enabled()
                          and (e.element_info.automation_id in ("1148", "1001")
                               or "file name" in e.window_text().lower())), None)
            if field is None:
                raise RuntimeError("Diagnostic report picker has no filename input")
            field.set_focus()
            field.type_keys("^a", set_foreground=True)
            field.type_keys(str(path), with_spaces=True, pause=0.01, set_foreground=True)
            if field.iface_value.CurrentValue != str(path):
                raise RuntimeError("Diagnostic report filename did not update")
            field.type_keys("{ESC}" if cancel else "{ENTER}", set_foreground=True)
            expected = "Сохранение отчёта отменено." if cancel else f"Отчёт сохранён: {path.name}"
            for _ in range(35):
                if any(expected in t.window_text() for t in report.descendants(control_type="Text")):
                    break
                time.sleep(0.2)
            else:
                raise RuntimeError("Diagnostic report Save did not report outcome")
            if cancel and path.exists():
                raise RuntimeError("Cancelling diagnostic report Save created a file")

        search = next((e for e in report.descendants(control_type="Edit")
                       if e.element_info.automation_id == "DxfDiagnosticSearchBox"), None)
        save_button = next(b for b in report.descendants(control_type="Button")
                           if b.window_text() == "Сохранить показанный отчёт (.txt)")
        if search is None:
            raise RuntimeError("Missing offline diagnostic search field")

        def search_for(query, expected_codes):
            search.iface_value.SetValue(query)
            for _ in range(25):
                rows = [x.window_text().split(":", 1)[0] for x in report.descendants(control_type="ListItem")]
                if rows == expected_codes and save_button.is_enabled() == bool(rows):
                    return
                time.sleep(0.2)
            raise RuntimeError("Diagnostic search returned wrong rows: " + repr((query, rows)))

        search_for("dxf-2004", ["DXF-2004"])
        search_for("повреждена структура", ["DXF-1003"])
        search_for("unsupported entity spline", ["DXF-2004"])
        export_report(search_path)
        searched_text = search_path.read_text(encoding="utf-8")
        if ("Поиск: unsupported entity spline" not in searched_text or "DXF-2004:" not in searched_text
                or any(code + ":" in searched_text for code in ("DXF-1003", "DXF-1005", "DXF-2001"))):
            raise RuntimeError("Saved diagnostics differ from the actual displayed search results")
        technical = searched_text.split("Технические подробности: ", 1)[1].strip()
        if "Unsupported entity SPLINE skipped" not in technical:
            raise RuntimeError("Russian report lost the original SPLINE detail: " + technical)
        diagnostic_language("Справка и отчёт: RU")
        diagnostic_details_contain("Code: DXF-2004", "Technical details (original): " + technical)
        export_report(english_path)
        english = english_path.read_text(encoding="utf-8")
        if (not all(m in english for m in ("Search: unsupported entity spline", "DXF-2004:",
                                           "Not clearance for cutting.", "Problem coordinates: unknown.",
                                           "Repair availability: Automatic repair is not available.",
                                           f"line {source_lines.index('SPLINE')}."))
                or any(code + ":" in english for code in ("DXF-1003", "DXF-1005", "DXF-2001"))
                or english.split("Technical details (original): ", 1)[-1].strip() != technical):
            raise RuntimeError("Native English report differs from Russian source details or the selected diagnostic")
        diagnostic_language("Справка и отчёт: EN")
        diagnostic_details_contain("代码：DXF-2004", "技术详情（原文）：" + technical)
        search_for("不支持此 DXF 实体类型", ["DXF-2004"])
        export_report(chinese_path)
        chinese = chinese_path.read_text(encoding="utf-8")
        if (not all(m in chinese for m in ("不表示可切割", "DXF-2004:", "问题坐标：未知。",
                                           f"第 {source_lines.index('SPLINE')} 行",
                                           "技术详情（原文）：" + technical))
                or any(code + ":" in chinese for code in ("DXF-1003", "DXF-1005", "DXF-2001"))):
            raise RuntimeError("Chinese report altered diagnostic selection or technical details")
        diagnostic_language("Справка и отчёт: 中文")
        diagnostic_details_contain("Код: DXF-2004", "Доступность ремонта:")
        print("GUI DXF Chinese diagnostic help PASS: selection, native UTF-8 export and original details")
        print("GUI DXF bilingual diagnostic help PASS: language switch, selection preserved, native filtered export")
        search_for("no matching diagnostic 9000", [])
        search.iface_value.SetValue("")
        diagnostic_filter("Ошибки (", "DXF-1005", "DXF-2001")
        print("GUI DXF diagnostic search PASS: exact code, RU/EN text, empty results and matching export")

        export_report(filtered_path, cancel=True)
        export_report(filtered_path)
        filtered = filtered_path.read_text(encoding="utf-8")
        if (not all(marker in filtered for marker in
                    ("DXF-1005", "DXF-1003", "DXF-2004", "Не является разрешением на резку",
                     f"начало первого проблемного объекта, строка №{source_lines.index('LINE')}.",
                     f"начало первого проблемного объекта, строка №{source_lines.index('SPLINE')}."))
                or "DXF-2001" in filtered):
            raise RuntimeError("Filtered diagnostics export does not preserve distinct read causes")
        next(b for b in report.descendants(control_type="Button")
             if b.window_text().startswith("Все (")).iface_invoke.Invoke()
        for _ in range(25):
            if any(row.window_text().startswith("DXF-2001:")
                   for row in report.descendants(control_type="ListItem")):
                break
            time.sleep(0.2)
        else:
            raise RuntimeError("All diagnostics filter did not show information before saving")
        export_report(full_path)
        full = full_path.read_text(encoding="utf-8")
        if not all(code in full for code in ("DXF-1005", "DXF-1003", "DXF-2004", "DXF-2001")):
            raise RuntimeError("Full diagnostics export does not contain both categories")
        print("GUI native DXF diagnostic report PASS: cancel and filtered/full UTF-8 saves")
        next(b for b in report.descendants(control_type="Button")
             if b.window_text() == "Закрыть").iface_invoke.Invoke()
        for _ in range(30):
            if not any(w.process_id() == launched.pid and w.is_visible()
                       and "Диагностика DXF" in w.window_text()
                       for w in Desktop(backend="uia").windows()):
                break
            time.sleep(0.2)
        else:
            raise RuntimeError("DXF diagnostic window did not close")
        add_hole = next(b for b in app.descendants(control_type="Button")
                        if b.window_text() == "Добавить круглое отверстие (предпросмотр)")
        add_hole.iface_invoke.Invoke()
        for _ in range(30):
            texts = [x.window_text() for x in app.descendants(control_type="Text")]
            if any("Добавление отверстия отклонено" in t and "только для диагностики" in t for t in texts):
                break
            time.sleep(0.2)
        else:
            raise RuntimeError("Partial DXF was not refused by the actual edit action; status: "
                               + repr(texts[-24:]))
        next(b for b in app.descendants(control_type="Button")
             if b.window_text() == "Отменить изменение").iface_invoke.Invoke()
        for _ in range(30):
            if any("Нет изменений DXF для отмены" in t.window_text()
                   for t in app.descendants(control_type="Text")):
                break
            time.sleep(0.2)
        else:
            raise RuntimeError("Refused edit must not create an Undo entry")
        if bad_dxf.read_bytes() != original:
            raise RuntimeError("Diagnostic-only inspection modified the source DXF")
        print("GUI partial DXF PASS: observed counts, DXF-1005 and edit refused")
    finally:
        launched.terminate()
        try:
            launched.wait(timeout=5)
        except subprocess.TimeoutExpired:
            launched.kill()




def probe_broken_dxf_pair(executable):
    """The ordinary import refuses this file; only the opt-in path shows its prefix."""
    source = pathlib.Path(__file__).resolve().parent / "fixtures" / "diagnostics" / "broken-entity-pair.dxf"
    original = source.read_bytes()

    def wait_for(check, reason):
        for _ in range(35):
            result = check()
            if result:
                return result
            time.sleep(0.2)
        raise RuntimeError(reason)

    for option in ("--open-dxf", "--diagnose-dxf-prefix"):
        proc = show_tools([str(executable), option, str(source)], cwd=executable.parent)

        def find_window(title):
            return next((w for w in Desktop(backend="uia").windows()
                         if w.process_id() == proc.pid and title in w.window_text()), None)

        def button(window, title):
            return next((b for b in window.descendants(control_type="Button")
                         if b.window_text() == title), None)

        def has_text(window, *pieces):
            return any(all(piece in t.window_text() for piece in pieces)
                       for t in window.descendants(control_type="Text"))

        try:
            app = wait_for(lambda: find_window("AI CutPro"), "DXF import window missing")
            if option == "--open-dxf":
                wait_for(lambda: has_text(app, "Не удалось прочитать DXF"), "Strict import did not reject the broken pair")
                continue
            wait_for(lambda: has_text(app, "Объектов для просмотра: 1; пропущено: 1.",
                                       "Строка 45:", "число отсутствующих объектов неизвестно"),
                     "Diagnostic prefix did not report the boundary and unknown remainder")
            report_title = "Диагностика DXF"
            label = "Диагностика DXF (все замечания)"
            wait_for(lambda: button(app, label), "No diagnostic report button").iface_invoke.Invoke()
            report = wait_for(lambda: find_window(report_title), "Diagnostic report did not open")
            row = wait_for(lambda: next((r for r in report.descendants(control_type="ListItem")
                                         if r.window_text().startswith("DXF-1005:")), None),
                           "Diagnostic report has no DXF-1005")
            row.iface_selection_item.Select()
            wait_for(lambda: has_text(report, "Строка 45:", "нечисловой код группы")
                             and has_text(report, "строка кода группы №45", "Координаты проблемы: не определены"),
                     "Diagnostic report does not explain the exact hard stop")
            wait_for(lambda: button(report, "Закрыть"), "Diagnostic report close not found").iface_invoke.Invoke()
            wait_for(lambda: not find_window(report_title), "Diagnostic report did not close")
            for title, status in (
                ("Сохранить проверенные контуры DXF", "Сохранение DXF отклонено"),
                ("Экранные контуры DXF", "Экранные контуры DXF недоступны"),
                ("Добавить круглое отверстие (предпросмотр)", "Добавление отверстия отклонено"),
                ("Отменить изменение", "Нет изменений DXF для отмены"),
            ):
                wait_for(lambda: button(app, title), "Action not found: " + title).iface_invoke.Invoke()
                wait_for(lambda: has_text(app, status), "Diagnostic prefix allowed: " + title)
        finally:
            proc.terminate()
            try:
                proc.wait(timeout=5)
            except subprocess.TimeoutExpired:
                proc.kill()
    if source.read_bytes() != original:
        raise RuntimeError("DXF diagnostic prefix modified the original file")
    print("GUI DXF confirmed prefix PASS: strict rejection, DXF-1005 line, no edit/export/route")


def probe_mixed_dxf_layout(executable, spatial=False):
    """Require diagnostic-only behavior on a mixed paper/3D DXF."""
    fixtures = pathlib.Path(__file__).resolve().parent / "fixtures"
    if spatial:
        source = fixtures / "lgdxrobot2" / "PC_Plate_117mm_122mm.dxf"
        counts = "Объектов для просмотра: 44; пропущено: 88."
        diagnostic = "DXF-2005: Не подтверждена плоская геометрия"
        explanation = "проекция на XY не выполнялась."
        advice = "проверьте плоскость модели"
    else:
        source = fixtures / "layout" / "r2000-model-and-paper.dxf"
        counts = "Объектов для просмотра: 1; пропущено: 2."
        diagnostic = "DXF-2003: Объект оформления листа исключён"
        explanation = "не к геометрии модели"
        advice = "вкладку «Модель»"
    original = source.read_bytes()
    proc = show_tools([str(executable), "--open-dxf", str(source)], cwd=executable.parent)

    def await_value(check, label):
        for _ in range(35):
            value = check()
            if value:
                return value
            if proc.poll() is not None:
                break
            time.sleep(0.2)
        raise RuntimeError("Mixed DXF GUI: missing " + label)

    def find_window(title):
        return next((w for w in Desktop(backend="uia").windows(process=proc.pid, visible_only=True)
                     if w.process_id() == proc.pid and w.is_visible()
                     and title in w.window_text()), None)

    def labels(win):
        return [t.window_text() for t in win.descendants(control_type="Text")]

    try:
        main = await_value(lambda: find_window("AI CutPro"), "main window")
        await_value(lambda: any(counts in t for t in labels(main)), "expected preview and omitted counts")
        next(b for b in main.descendants(control_type="Button")
             if b.window_text() == "Диагностика DXF (все замечания)").iface_invoke.Invoke()
        report = await_value(lambda: find_window("Диагностика DXF"), "diagnostic report")
        item = await_value(lambda: next((row for row in report.descendants(control_type="ListItem")
                           if diagnostic in row.window_text()), None), diagnostic)
        item.iface_selection_item.Select()
        await_value(lambda: any(explanation in t and advice in t for t in labels(report)), "plain-language reason and advice")
        next(b for b in report.descendants(control_type="Button")
             if b.window_text() == "Закрыть").iface_invoke.Invoke()
        await_value(lambda: not find_window("Диагностика DXF"), "report closed")
        next(b for b in main.descendants(control_type="Button")
             if b.window_text() == "Добавить круглое отверстие (предпросмотр)").iface_invoke.Invoke()
        await_value(lambda: any("Добавление отверстия отклонено" in t and "только для диагностики" in t
                                for t in labels(main)), "original drawing refused for editing")
        if source.read_bytes() != original:
            raise RuntimeError("Mixed layout probe modified the source DXF")
        if spatial:
            print("GUI spatial DXF omission PASS: preview 44, skipped 88; DXF-2005, edit refused, original unchanged")
        else:
            print("GUI mixed DXF layout PASS: preview 1, skipped 2; DXF-2003, edit refused, original unchanged")
    finally:
        proc.terminate()
        try:
            proc.wait(timeout=5)
        except subprocess.TimeoutExpired:
            proc.kill()


def probe_dxf_contour_screen(executable, quarter_turn=False):
    """Render two real DXF rings, then prove a smaller sheet rejects the old preview."""
    target = (pathlib.Path.cwd() / "dist" / "screen_contours.dxf").resolve()
    target.write_text("\n".join([
        "0","SECTION","2","HEADER","9","$INSUNITS","70","4","0","ENDSEC",
        "0","SECTION","2","ENTITIES",
        "0","LWPOLYLINE","8","MODEL","90","4","70","1","10","200","20","200",
        "10","1400","20","200","10","1400","20","1000","10","200","20","1000",
        "0","CIRCLE","8","MODEL","10","600","20","600","40","150",
        "0","ENDSEC","0","EOF",""
    ]), encoding="ascii")
    original = target.read_bytes()
    proc = show_tools([str(executable), "--open-dxf", str(target)], cwd=executable.parent)

    def await_value(check, label):
        for _ in range(40):
            value = check()
            if value:
                return value
            if proc.poll() is not None:
                break
            time.sleep(0.2)
        labels = (main.descendants(control_type="Text") if main is not None else [])
        raise RuntimeError("DXF contour screen GUI: missing " + label
                           + "; process=" + repr(proc.poll())
                           + "; windows=" + repr([w.window_text() for w in windows()])
                           + "; status=" + repr([t.window_text() for t in labels
                                                 if "Экранные" in t.window_text() or "DXF:" in t.window_text()]))

    def windows():
        roots = [w for w in Desktop(backend="uia").windows(process=proc.pid, visible_only=True)
                 if w.process_id() == proc.pid and w.is_visible()]
        # Owned Avalonia modal windows are not always top-level UIA entries.
        owned = [w for root in roots for w in root.descendants(control_type="Window")
                 if w.process_id() == proc.pid and w.is_visible()]
        return roots + owned

    def find_window(title):
        return next((w for w in windows() if title in w.window_text()), None)

    def click(win, label):
        await_value(lambda: next((b for b in win.descendants(control_type="Button")
                                  if b.window_text() == label), None), label).iface_invoke.Invoke()

    def status(win, fragment):
        await_value(lambda: any(fragment in t.window_text()
                               for t in win.descendants(control_type="Text")), fragment)

    main = None
    try:
        main = await_value(lambda: find_window("AI CutPro"), "main window")
        status(main, "DXF:")
        if quarter_turn:
            def control(kind, automation_id):
                return await_value(lambda: next((c for c in main.descendants(control_type=kind)
                                   if c.element_info.automation_id == automation_id), None), automation_id)
            control("Edit", "SheetWidthBox").iface_value.SetValue("810")
            control("Edit", "DxfDisplayCopiesBox").iface_value.SetValue("1")
            click(main, "Применить размеры")
            status(main, "Размеры стола и листа обновлены")
            choice = control("CheckBox", "DxfDisplayQuarterTurnBox")
            if choice.iface_toggle.CurrentToggleState != 0:
                raise RuntimeError("Quarter turn must start unchecked")
            click(main, "Разместить копии DXF (экран)")
            status(main, "Габариты чертежа с полями не помещаются на листе.")
            choice.iface_toggle.Toggle()
            await_value(lambda: choice.iface_toggle.CurrentToggleState == 1, "quarter turn enabled explicitly")
            click(main, "Разместить копии DXF (экран)")
            turned = await_value(lambda: find_window("Экранные контуры DXF"), "rotated screen")
            status(turned, "Поворот 90°: 1.")
            status(turned, "Материальные контуры: 1; вырезы: 1.")
            status(turned, "Без CAM и команд станку.")
            def drawn_rotated_rings():
                colors = turned.capture_as_image().convert("RGB").getcolors(maxcolors=2_000_000) or []
                counts = {rgb: count for count, rgb in colors}
                return counts.get((75, 213, 244), 0) >= 20 and counts.get((247, 126, 187), 0) >= 20
            await_value(drawn_rotated_rings, "rotated shell and hole are rendered")
            click(turned, "Закрыть контуры")
            await_value(lambda: not find_window("Экранные контуры DXF"), "rotated screen closed")
            if target.read_bytes() != original:
                raise RuntimeError("Quarter turn changed source DXF")
            print("GUI DXF display quarter turn PASS: unchecked refusal, explicit 90°, rendered shell and hole")
            gap = control("Edit", "DxfDisplayClearanceBox")
            gap.iface_value.SetValue("101")
            click(main, "Разместить копии DXF (экран)")
            status(main, "укажите целые поля и зазоры от 1 до 100 мм")
            gap.iface_value.SetValue("6")
            click(main, "Разместить копии DXF (экран)")
            status(main, "Габариты чертежа с полями не помещаются на листе.")
            if find_window("Экранные контуры DXF"):
                raise RuntimeError("Too-small sheet exposed a result at the requested clearance")
            gap.iface_value.SetValue("4")
            click(main, "Разместить копии DXF (экран)")
            turned = await_value(lambda: find_window("Экранные контуры DXF"), "custom-gap screen")
            status(turned, "Поля и зазоры 4 мм.")
            status(turned, "Материальные контуры: 1; вырезы: 1.")
            await_value(drawn_rotated_rings, "custom-gap shell and hole drawn")
            click(turned, "Закрыть контуры")
            await_value(lambda: not find_window("Экранные контуры DXF"), "custom-gap screen closed")
            if target.read_bytes() != original:
                raise RuntimeError("Changing display clearance changed the input")
            print("GUI DXF display clearance PASS: invalid refused, 6 mm no fit, 4 mm complete, input unchanged")
            return
        click(main, "Экранные контуры DXF")
        screen = await_value(lambda: find_window("Экранные контуры DXF"), "separate preview window")
        status(screen, "Материальные контуры: 1; вырезы: 1.")
        status(screen, "Без CAM и команд станку.")
        def drawn_rings():
            colors = screen.capture_as_image().convert("RGB").getcolors(maxcolors=2_000_000)
            if colors is None:
                return False
            counts = {rgb: count for count, rgb in colors}
            return counts.get((75, 213, 244), 0) >= 20 and counts.get((247, 126, 187), 0) >= 20
        await_value(drawn_rings, "cyan material and pink cutout rendered on canvas")
        status(screen, "На экране: 2 из 2 колец. Экран остановлен.")
        click(screen, "Сначала")
        status(screen, "На экране: 0 из 2 колец. Экран остановлен.")
        click(screen, "Следующее кольцо")
        status(screen, "На экране: 1 из 2 колец. Экран остановлен.")

        def first_ring_only():
            colors = screen.capture_as_image().convert("RGB").getcolors(maxcolors=2_000_000)
            if colors is None:
                return False
            counts = {rgb: count for count, rgb in colors}
            return counts.get((247, 126, 187), 0) >= 20 and counts.get((75, 213, 244), 0) == 0

        await_value(first_ring_only, "step renders the first ring without a transition or outer boundary")
        click(screen, "Воспроизвести контуры")
        status(screen, "На экране: 2 из 2 колец. Экран остановлен.")
        await_value(drawn_rings, "playback draws both independently verified rings")
        print("GUI DXF display playback PASS: visible step, completion and no commands")
        click(screen, "Закрыть контуры")
        await_value(lambda: not find_window("Экранные контуры DXF"), "snapshot closed")
        click(main, "Разместить копии DXF (экран)")
        screen = await_value(lambda: find_window("Экранные контуры DXF"), "copy layout window")
        status(screen, "Копий чертежа: 2. Поля и зазоры 5 мм.")
        status(screen, "Материальные контуры: 2; вырезы: 2.")
        status(screen, "На экране: 4 из 4 колец.")
        def drawn_copy_holes():
            shot = screen.capture_as_image().convert("RGB")
            midpoint = shot.width // 2
            def has_ring(left, right):
                colors = shot.crop((left, 0, right, shot.height)).getcolors(maxcolors=2_000_000) or []
                return any(rgb == (247, 126, 187) and count >= 20 for count, rgb in colors)
            return has_ring(0, midpoint) and has_ring(midpoint, shot.width)
        await_value(drawn_copy_holes, "pink hole rendered in each copy")
        click(screen, "Закрыть контуры")
        await_value(lambda: not find_window("Экранные контуры DXF"), "copy layout closed")
        width = await_value(lambda: next((box for box in main.descendants(control_type="Edit")
                                         if box.element_info.automation_id == "SheetWidthBox"), None),
                            "sheet width")
        width.iface_value.SetValue("500")
        await_value(lambda: width.iface_value.CurrentValue == "500", "changed width")
        click(main, "Применить размеры")
        status(main, "Размеры стола и листа обновлены")
        click(main, "Экранные контуры DXF")
        status(main, "выходит за границы листа")
        if find_window("Экранные контуры DXF") or target.read_bytes() != original:
            raise RuntimeError("Refused preview reused old geometry or changed source DXF")
        click(main, "Разместить копии DXF (экран)")
        status(main, "Габариты чертежа с полями не помещаются на листе.")
        if find_window("Экранные контуры DXF") or target.read_bytes() != original:
            raise RuntimeError("Copy layout refusal reused a screen or changed the source")
        print("GUI DXF display copies PASS: two drawn holes, smaller sheet refused, unchanged source")
        print("GUI DXF contour screen PASS: two drawn colors, no commands, smaller sheet refused")
    finally:
        proc.terminate()
        try:
            proc.wait(timeout=5)
        except subprocess.TimeoutExpired:
            proc.kill()


def probe_dxf_batch_screen(executable, height_rows=False, free_rectangles=False, orientations=False, quantities=False,
                           real_batch_audit=None, layout_recipe=False):
    from windows_dxf_picker import choose_dxf

    directory = (pathlib.Path.cwd() / "dist").resolve()
    directory.mkdir(parents=True, exist_ok=True)
    a, b, broken = [directory / name for name in ("batch-a.dxf", "batch-b.dxf", "batch-invalid.dxf")]
    header = ["0","SECTION","2","HEADER","9","$INSUNITS","70","4","0","ENDSEC","0","SECTION","2","ENTITIES"]
    ending = ["0","ENDSEC","0","EOF",""]
    a.write_text("\n".join(header + [
        "0","LWPOLYLINE","8","MODEL","90","4","70","1","10","200","20","200",
        "10","1400","20","200","10","1400","20","1000","10","200","20","1000",
        "0","CIRCLE","8","MODEL","10","600","20","600","40","150"] + ending), encoding="ascii")
    b.write_text("\n".join(header + ["0","CIRCLE","8","MODEL","10","850","20","650","40","350",
        "0","CIRCLE","8","MODEL","10","850","20","650","40","150"] + ending), encoding="ascii")
    broken.write_bytes(b"%PDF-1.6\nnot a DXF\n")
    height_files = []
    if height_rows:
        for index, (width, height) in enumerate(((500, 200), (400, 700), (400, 700), (500, 200))):
            source = directory / f"height-{index + 1}.dxf"
            source.write_text("\n".join(header + [
                "0","LWPOLYLINE","8","MODEL","90","4","70","1","10","0","20","0",
                "10",str(width),"20","0","10",str(width),"20",str(height),"10","0","20",str(height),
                "0","CIRCLE","8","MODEL","10",str(110 + index * 10),"20","100","40","30"
            ] + ending), encoding="ascii")
            height_files.append(source)
    free_files = []
    if free_rectangles or quantities or layout_recipe:
        for index, (width, height) in enumerate(((55, 100), (40, 45), (40, 45))):
            source = directory / f"free-rectangle-{index + 1}.dxf"
            source.write_text("\n".join(header + [
                "0","LWPOLYLINE","8","MODEL","90","4","70","1","10","0","20","0",
                "10",str(width),"20","0","10",str(width),"20",str(height),"10","0","20",str(height),
                "0","CIRCLE","8","MODEL","10","12","20","10","40","3"
            ] + ending), encoding="ascii")
            free_files.append(source)
    orientation_files = []
    if orientations:
        for name, width, height in (("tall", 60, 100), ("wide", 77, 25), ("short", 25, 18)):
            source = directory / f"orientation-{name}.dxf"
            source.write_text("\n".join(header + [
                "0","LWPOLYLINE","8","MODEL","90","4","70","1","10","0","20","0",
                "10",str(width),"20","0","10",str(width),"20",str(height),"10","0","20",str(height),
                "0","CIRCLE","8","MODEL","10","12","20","10","40","3"
            ] + ending), encoding="ascii")
            orientation_files.append(source)
    real_files = (() if real_batch_audit is None else tuple(
        real_batch_audit.parent / "input" / name
        for name in ("lattepanda-stand.dxf", "turing-back.dxf", "ribbon.dxf")))
    originals = {p: p.read_bytes() for p in (a, b, broken, *height_files, *free_files, *orientation_files, *real_files)}
    proc = show_tools([str(executable), "--open-dxf", str(real_files[0] if real_files else a)], cwd=executable.parent)

    def windows():
        roots = [w for w in Desktop(backend="uia").windows(process=proc.pid, visible_only=True) if w.process_id() == proc.pid and w.is_visible()]
        return roots + [w for root in roots for w in root.descendants(control_type="Window")
                        if w.process_id() == proc.pid and w.is_visible()]

    def wait(check, label):
        for _ in range(40):
            if value := check():
                return value
            if proc.poll() is not None:
                break
            time.sleep(0.2)
        raise RuntimeError(f"DXF batch GUI: missing {label}; windows={[w.window_text() for w in windows()]}")

    def click(window, label):
        match = wait(lambda: next((b for b in window.descendants(control_type="Button")
                                  if b.window_text() == label and b.is_enabled()), None), label)
        match.iface_invoke.Invoke()

    def status(window, label):
        wait(lambda: any(label in t.window_text() for t in window.descendants(control_type="Text")), label)

    def screen_now():
        return next((w for w in windows() if "Экранные контуры DXF" in w.window_text()), None)

    def by_id(window, kind, automation_id):
        return wait(lambda: next((c for c in window.descendants(control_type=kind)
                    if c.element_info.automation_id == automation_id), None), automation_id)

    def pick(*paths):
        click(main, "Разместить разные DXF (экран)")
        choose_dxf(windows, wait, "Выбрать DXF для экранной раскладки", paths)

    try:
        main = wait(lambda: next((w for w in windows() if "AI CutPro" in w.window_text()), None), "main")
        status(main, "DXF:")
        if layout_recipe:
            import hashlib
            import json

            width = by_id(main, "Edit", "SheetWidthBox")
            height = by_id(main, "Edit", "SheetHeightBox")
            gap = by_id(main, "Edit", "DxfDisplayClearanceBox")
            project = by_id(main, "Edit", "ProjectNameBox")
            original_project = project.iface_value.CurrentValue
            width.iface_value.SetValue("109")
            height.iface_value.SetValue("110")
            gap.iface_value.SetValue("4")
            click(main, "Применить размеры")
            status(main, "Раскрой листа 109 × 110 мм")
            pick(*free_files)
            screen = wait(screen_now, "source layout")
            status(screen, "Материальные контуры: 3; вырезы: 3.")
            status(screen, "Поля и зазоры 4 мм.")
            output = directory / "native-layout-settings.json"
            output.unlink(missing_ok=True)
            save_title = "Сохранить настройки экранной раскладки"
            click(screen, "Сохранить настройки раскладки")
            choose_dxf(windows, wait, save_title, output, key="{ESC}")
            status(screen, "Сохранение настроек раскладки отменено.")
            if output.exists():
                raise RuntimeError("Cancelling layout recipe created a file")
            click(screen, "Сохранить настройки раскладки")
            choose_dxf(windows, wait, save_title, output)
            status(screen, "Настройки экранной раскладки сохранены: native-layout-settings.json")
            data = output.read_bytes()
            recipe = json.loads(data)
            hashes = {path.name: hashlib.sha256(path.read_bytes()).hexdigest() for path in free_files}
            if ((recipe["widthMm"], recipe["heightMm"], recipe["clearanceMm"]) != (109, 110, 4)
                    or recipe["allowQuarterTurn"] or len(recipe["sources"]) != 3
                    or any(source["quantity"] != 1 for source in recipe["sources"])
                    or {source["name"]: source["sha256"] for source in recipe["sources"]} != hashes
                    or b"LWPOLYLINE" in data
                    or list(directory.glob(".aicutpro-recipe-*.tmp"))):
                raise RuntimeError("Saved layout recipe does not contain the exact settings and source identities")
            click(screen, "Закрыть контуры")
            wait(lambda: screen_now() is None, "original layout closed")
            width.iface_value.SetValue("150")
            height.iface_value.SetValue("150")
            gap.iface_value.SetValue("9")
            click(main, "Применить размеры")
            status(main, "Раскрой листа 150 × 150 мм")

            def select_recipe():
                by_id(main, "Button", "OpenDxfLayoutRecipeButton").iface_invoke.Invoke()
                choose_dxf(windows, wait, "Открыть настройки экранной раскладки", output)

            select_recipe()
            choose_dxf(windows, wait, "Выбрать исходные DXF для повтора", free_files, key="{ESC}")
            status(main, "Выбор исходных DXF отменён. Проект не изменён.")
            if screen_now() is not None:
                raise RuntimeError("Cancel opened a recipe preview")
            altered = directory / "changed-native-layout-input.dxf"
            altered.write_bytes(free_files[0].read_bytes() + b"\n")
            select_recipe()
            choose_dxf(windows, wait, "Выбрать исходные DXF для повтора", (altered, *free_files[1:]))
            status(main, "Повтор экранной раскладки отклонён.")
            status(main, "Изменён или не выбран исходный DXF")
            if screen_now() is not None:
                raise RuntimeError("Changed source produced a partial or old screen")
            select_recipe()
            choose_dxf(windows, wait, "Выбрать исходные DXF для повтора", tuple(reversed(free_files)))
            screen = wait(screen_now, "repeated original layout")
            status(screen, "Лист 109 × 110 мм. Материальные контуры: 3; вырезы: 3.")
            status(screen, "Поля и зазоры 4 мм.")
            status(screen, "На экране: 6 из 6 колец.")
            for number, source in enumerate(recipe["sources"], start=1):
                status(screen, f"№{number}: {source['name']}")
            click(screen, "Закрыть контуры")
            wait(lambda: screen_now() is None, "repeated layout closed")
            status(main, "Экранная раскладка повторена. Активный чертёж, лист и проект не изменены.")
            if (width.iface_value.CurrentValue != "150" or height.iface_value.CurrentValue != "150"
                    or gap.iface_value.CurrentValue != "9" or project.iface_value.CurrentValue != original_project
                    or output.read_bytes() != data
                    or any(path.read_bytes() != content for path, content in originals.items())):
                raise RuntimeError("Recipe replay changed the active project, source, settings or recipe bytes")
            print("GUI DXF layout recipe PASS: native cancel/save/reopen, byte mismatch refused, project unchanged")

            click(main, "Создать новый проект")
            click(main, "Подтвердить новый проект без сохранения")
            status(main, "Создан новый редактируемый проект.")
            replay_button = "ReplayProjectLayoutRecipeButton"
            by_id(main, "Button", replay_button).iface_invoke.Invoke()
            status(main, "С проектом не связана экранная раскладка.")
            select_recipe()
            choose_dxf(windows, wait, "Выбрать исходные DXF для повтора", free_files)
            screen = wait(screen_now, "verified recipe to link")
            click(screen, "Связать с проектом")
            wait(lambda: screen_now() is None, "linked layout closed")
            status(main, "Раскладка связана с рабочим проектом.")
            project_file = directory / "native-project-with-recipe.json"
            project_file.unlink(missing_ok=True)
            click(main, "Сохранить проект (.json)")
            choose_dxf(windows, wait, "Сохранить рабочий проект AI CutPro", project_file)
            status(main, "Проект сохранён в JSON без DXF.")
            project_data = project_file.read_bytes()
            linked = json.loads(project_data).get("ScreenLayoutRecipe")
            if linked != recipe or b"LWPOLYLINE" in project_data:
                raise RuntimeError("The project omitted the exact recipe or embedded source DXFs")

            click(main, "Создать новый проект")
            status(main, "Создан новый редактируемый проект.")
            by_id(main, "Button", replay_button).iface_invoke.Invoke()
            status(main, "С проектом не связана экранная раскладка.")
            click(main, "Открыть проект (.json)")
            choose_dxf(windows, wait, "Открыть рабочий проект AI CutPro", project_file)
            status(main, "открыт: 1 деталей")
            by_id(main, "Button", replay_button).iface_invoke.Invoke()
            choose_dxf(windows, wait, "Выбрать исходные DXF для повтора", (altered, *free_files[1:]))
            status(main, "Изменён или не выбран исходный DXF")
            if screen_now() is not None:
                raise RuntimeError("An altered source was accepted by the project recipe")
            by_id(main, "Button", replay_button).iface_invoke.Invoke()
            choose_dxf(windows, wait, "Выбрать исходные DXF для повтора", tuple(reversed(free_files)))
            screen = wait(screen_now, "repeated layout from JSON project")
            status(screen, "Лист 109 × 110 мм. Материальные контуры: 3; вырезы: 3.")
            click(screen, "Сравнить размеры листа")
            comparison = wait(lambda: next((w for w in windows()
                              if "Сравнение листов" in w.window_text()), None), "saved sheet comparison")
            status(comparison, "Сохранённый лист 109 × 110 мм. Размещений: 3;")
            alternate_width = by_id(comparison, "Edit", "DxfCompareSheetWidth")
            alternate_height = by_id(comparison, "Edit", "DxfCompareSheetHeight")
            alternate_width.iface_value.SetValue("150")
            alternate_height.iface_value.SetValue("150")
            click(comparison, "Проверить другой лист")
            status(comparison, "Другой лист 150 × 150 мм. Размещений: 3;")
            status(comparison, "экранные поля и зазоры: 4 мм.")
            alternate_width.iface_value.SetValue("50")
            click(comparison, "Проверить другой лист")
            status(comparison, "Другой лист 50 × 150 мм. Раскладка отклонена.")
            alternate_width.iface_value.SetValue("100000")
            click(comparison, "Проверить другой лист")
            status(comparison, "Лист выходит за границы текущего виртуального стола.")
            status(comparison, "Проверенные варианты: 3 из 8.")
            status(comparison, "Другой лист 150 × 150 мм. Размещений: 3;")
            status(comparison, "Другой лист 50 × 150 мм. Раскладка отклонена.")
            status(comparison, "Наименьший по площади из проверенных листов: 109 × 110 мм (исходный).")
            click(comparison, "Очистить варианты")
            status(comparison, "Проверенные варианты: 0 из 8.")
            click(comparison, "Закрыть сравнение")
            status(screen, "Лист 109 × 110 мм. Материальные контуры: 3; вырезы: 3.")
            print("GUI sheet comparison set PASS: fit, two refusals, baseline ranking and clear")
            print("GUI verified recipe sheet comparison PASS: saved baseline, fit, narrow and table limits")
            click(screen, "Закрыть контуры")
            wait(lambda: screen_now() is None, "project layout closed")
            by_id(main, "Button", "RemoveProjectLayoutRecipeButton").iface_invoke.Invoke()
            status(main, "Раскладка отвязана от рабочего проекта.")
            click(main, "Создать новый проект")
            status(main, "Подтвердите создание нового проекта или отмените переход.")
            click(main, "Отменить смену проекта")
            status(main, "Смена проекта отменена.")
            by_id(main, "Button", replay_button).iface_invoke.Invoke()
            status(main, "С проектом не связана экранная раскладка.")
            if (project_file.read_bytes() != project_data or output.read_bytes() != data
                    or any(path.read_bytes() != content for path, content in originals.items())):
                raise RuntimeError("Link, replay or unlink changed a saved project, recipe file or DXF source")
            print("GUI project screen recipe PASS: link, project Save/Open, exact DXFs, unlink and no file writes")
            return

        if quantities:
            by_id(main, "Edit", "SheetWidthBox").iface_value.SetValue("145")
            by_id(main, "Edit", "SheetHeightBox").iface_value.SetValue("110")
            click(main, "Применить размеры")
            status(main, "Раскрой листа 145 × 110 мм")

            def quantity_dialog():
                by_id(main, "Button", "DxfBatchQuantitiesButton").iface_invoke.Invoke()
                choose_dxf(windows, wait, "Выбрать DXF для экранной раскладки", free_files[1:])
                dialog = wait(lambda: next((w for w in windows()
                              if "Количество деталей DXF" in w.window_text()), None), "DXF quantity dialog")
                counts = [by_id(dialog, "Edit", f"DxfQuantitySource{i}") for i in (1, 2)]
                if any(c.iface_value.CurrentValue != "1" for c in counts):
                    raise RuntimeError("Per-source quantities must start at one, without persisting an earlier attempt")
                if dialog.descendants(control_type="CheckBox"):
                    raise RuntimeError("Quantity-only mode exposed a rotation permission")
                return dialog, counts

            dialog, counts = quantity_dialog()
            counts[0].iface_value.SetValue("0")
            click(dialog, "Построить раскладку")
            status(dialog, "Файл №1: введите целое количество от 1 до 25.")
            counts[0].iface_value.SetValue("25")
            click(dialog, "Построить раскладку")
            status(dialog, "Всего не больше 25 копий. Сейчас: 26.")
            if screen_now() is not None:
                raise RuntimeError("Invalid counts showed a partial placement")
            print("GUI DXF display mixed quantities: invalid and aggregate limit refused")

            counts[0].iface_value.SetValue("2")
            click(dialog, "Построить раскладку")
            placed = wait(screen_now, "three-place layout")
            status(placed, "Источников: 2; размещений: 3.")
            status(placed, "Материальные контуры: 3; вырезы: 3.")
            status(placed, "Габарит всей раскладки: 130 × 45 мм.")
            status(placed, "Без поворота")
            click(placed, "Показать все")
            from pywinauto import mouse
            def point(x, y):
                canvas = wait(lambda: next((c for c in placed.descendants()
                              if c.element_info.automation_id == "DxfScreenDrawing"), None), "sheet geometry")
                bounds = canvas.rectangle()
                scale = min((bounds.width() - 36) / 145, (bounds.height() - 36) / 110)
                return (round((bounds.left + bounds.right) / 2 + (x - 72.5) * scale),
                        round((bounds.top + bounds.bottom) / 2 + (55 - y) * scale))

            mouse.click(coords=point(75, 35))
            status(placed, "Размещение №2. Источник №1")
            click(placed, "Показать только эту копию")
            status(placed, "Только размещение №2: 2 из 6 колец на листе.")
            mouse.click(coords=point(119, 35))
            status(placed, "Размещение №2. Источник №1")
            click(placed, "Вернуть всю раскладку")
            status(placed, "На экране: 6 из 6 колец.")
            mouse.click(coords=point(119, 35))
            status(placed, "Размещение №3. Источник №2")
            click(placed, "Показать только эту копию")
            status(placed, "Только размещение №3: 2 из 6 колец на листе.")
            click(placed, "Сначала")
            status(placed, "На экране: 0 из 6 колец.")
            wait(lambda: any(b.window_text() == "Показать только эту копию" and not b.is_enabled()
                            for b in placed.descendants(control_type="Button")), "focus disabled on partial preview")
            click(placed, "Показать все")
            status(placed, "На экране: 6 из 6 колец.")
            if any(p.read_bytes() != content for p, content in originals.items()):
                raise RuntimeError("Focusing an individual copy changed an input")
            print("GUI DXF display copy focus PASS: per-copy rings, hidden copy unselectable, restore and reset")
            click(placed, "Закрыть контуры")
            wait(lambda: screen_now() is None, "three-place layout closed")
            print("GUI DXF display mixed quantities: two copies of one source, one of the other")

            dialog, counts = quantity_dialog()
            click(dialog, "Отменить раскладку")
            status(main, "Экранная раскладка DXF отменена.")
            if screen_now() is not None or any(p.read_bytes() != content for p, content in originals.items()):
                raise RuntimeError("Cancelling counts opened a preview or changed an input")
            print("GUI DXF display mixed quantities PASS: input limits, 2+1 copies, original identities and cancellation")
            return
        if orientations:
            by_id(main, "Edit", "SheetWidthBox").iface_value.SetValue("105")
            by_id(main, "Edit", "SheetHeightBox").iface_value.SetValue("110")
            click(main, "Применить размеры")
            status(main, "Раскрой листа 105 × 110 мм")
            allow = by_id(main, "CheckBox", "DxfDisplayQuarterTurnBox")
            if allow.iface_toggle.CurrentToggleState != 0:
                raise RuntimeError("The batch must not start with the quarter-turn permission enabled")
            allow.iface_toggle.Toggle()
            wait(lambda: allow.iface_toggle.CurrentToggleState == 1, "batch quarter turns explicitly enabled")

            def orientation_dialog():
                pick(*orientation_files)
                dialog = wait(lambda: next((w for w in windows()
                              if "Ориентация файлов DXF" in w.window_text()), None), "DXF orientation dialog")
                choices = {source: wait(lambda: next((c for c in dialog.descendants(control_type="CheckBox")
                            if c.element_info.automation_id.startswith("DxfOrientationSource")
                            and source.name in c.window_text()), None), source.name) for source in orientation_files}
                if len({c.element_info.automation_id for c in choices.values()}) != len(orientation_files):
                    raise RuntimeError("Orientation selections were not independent")
                if any(c.iface_toggle.CurrentToggleState != 0 for c in choices.values()):
                    raise RuntimeError("Unselected DXF must keep original orientation; permissions must not persist")
                return dialog, choices

            options, choices = orientation_dialog()
            click(options, "Отменить раскладку")
            status(main, "Экранная раскладка DXF отменена.")
            if screen_now() is not None:
                raise RuntimeError("Cancelling the orientation dialog opened a layout")
            print("GUI DXF display source orientation: cancel produced no preview")

            options, choices = orientation_dialog()
            wide = choices[orientation_files[1]]
            wide.iface_toggle.Toggle()
            wait(lambda: wide.iface_toggle.CurrentToggleState == 1, "wide source individually allowed")
            click(options, "Построить раскладку")
            placed = wait(screen_now, "source-restricted layout")
            status(placed, "Запасная раскладка по свободным прямоугольникам.")
            status(placed, "Поворот 90°: 1.")
            status(placed, "Материальные контуры: 3; вырезы: 3.")
            click(placed, "Показать все")
            from pywinauto import mouse
            canvas = wait(lambda: next((c for c in placed.descendants()
                          if c.element_info.automation_id == "DxfScreenDrawing"), None), "screen geometry")
            bounds = canvas.rectangle()
            scale = min((bounds.width() - 36) / 105, (bounds.height() - 36) / 110)
            def point(x, y):
                return (round((bounds.left + bounds.right) / 2 + (x - 52.5) * scale),
                        round((bounds.top + bounds.bottom) / 2 + (55 - y) * scale))

            mouse.click(coords=point(88, 35))
            status(placed, "(orientation-wide.dxf).")
            status(placed, "Габарит 25 × 77 мм. Контуры: 1; вырезы: 1; поворот 90°.")
            mouse.click(coords=point(34, 45))
            status(placed, "(orientation-tall.dxf).")
            status(placed, "Габарит 60 × 100 мм. Контуры: 1; вырезы: 1; поворот 0°.")
            click(placed, "Закрыть контуры")
            wait(lambda: screen_now() is None, "source-restricted layout closed")
            print("GUI DXF display source orientation: wide rotated, tall kept its original orientation")

            options, choices = orientation_dialog()
            click(options, "Построить раскладку")
            status(main, "Экранная раскладка DXF отклонена.")
            status(main, "Для некоторых файлов поворот на 90° не разрешён.")
            if screen_now() is not None or any(p.read_bytes() != content for p, content in originals.items()):
                raise RuntimeError("Orientation refusal showed a partial layout or changed an input")
            print("GUI DXF display source orientation PASS: cancel, explicit per-source 90°, atomic refusal, unchanged inputs")
            return
        if free_rectangles or real_files:
            def set_sheet(w, h):
                for automation_id, value in (("SheetWidthBox", str(w)), ("SheetHeightBox", str(h))):
                    edit = wait(lambda: next((c for c in main.descendants(control_type="Edit")
                                             if c.element_info.automation_id == automation_id), None), automation_id)
                    edit.iface_value.SetValue(value)
                click(main, "Применить размеры")
                status(main, f"Раскрой листа {w} × {h} мм")

            if real_files:
                import hashlib
                import json
                from pywinauto import mouse
                from shapely.geometry import Polygon
                from shapely.ops import polylabel

                pinned = ("fd5be4252689db2af6fb8b34a0626426630f46ece09aece11ed3f6e71120cf12",
                          "e84173ff915c9d196993c14aa592fa80c3d0c13ebdb62e7bd36bd11bea722542",
                          "c143b6bf136a8f06c6591e1f76a33e2b69d144d3072cc8299089861a3af6fabb")
                if tuple(hashlib.sha256(originals[f]).hexdigest() for f in real_files) != pinned:
                    raise RuntimeError("The three pinned original DXF files do not match")
                audit = json.loads(real_batch_audit.read_text(encoding="utf-8-sig"))
                set_sheet(790, 450)
                pick(*real_files)
                screen = wait(screen_now, "three original DXF layout")
                status(screen, "Запасная раскладка по свободным прямоугольникам.")
                status(screen, "Источников: 3; размещений: 3.")
                status(screen, "Материальные контуры: 12; вырезы: 28.")
                status(screen, "На экране: 40 из 40 колец.")
                status(screen, "Без поворота; это не технологические параметры.")
                for number, (source, rings) in enumerate(zip(real_files, (11, 12, 17)), 1):
                    status(screen, f"№{number}: {source.name}")
                    # Use the exact core audit already compared to GEOS on Ubuntu
                    # only to pick a point well inside material on the displayed sheet.
                    # The expected native counts above and below are fixed independently.
                    part = [r for r in audit["Frames"] if r["CopyNumber"] == number]
                    material = Polygon()
                    for ring in part:
                        material = material.symmetric_difference(Polygon([(p["X"], p["Y"])
                                                       for p in ring["Polyline"]]))
                    component = (material if material.geom_type == "Polygon" else
                                 max(material.geoms, key=lambda g: g.area))
                    point = polylabel(component, tolerance=0.25)
                    if component.boundary.distance(point) < 3:
                        raise RuntimeError("No stable click point in the audited original")
                    canvas = wait(lambda: next((c for c in screen.descendants()
                                  if c.element_info.automation_id == "DxfScreenDrawing"), None), "sheet geometry")
                    rect = canvas.rectangle()
                    scale = min((rect.width() - 36) / 790, (rect.height() - 36) / 450)
                    if number == 2:
                        def open_copy_list():
                            click(screen, "Выбрать размещение из списка")
                            return wait(lambda: next((w for w in windows()
                                        if "Размещения на экранном листе" in w.window_text()), None), "placement list")

                        picker = open_copy_list()
                        click(picker, "Отмена")
                        status(screen, f"Размещение №1. Источник №1 ({real_files[0].name}).")
                        picker = open_copy_list()
                        listing = wait(lambda: next((c for c in picker.descendants()
                                       if c.element_info.automation_id == "DxfPlacementList"), None),
                                       "keyboard placement list")
                        status(picker, "Выбрано размещение №1.")
                        listing.type_keys("{HOME}{DOWN}", pause=0.15, set_foreground=True)
                        status(picker, "Выбрано размещение №2.")
                        click(picker, "Выбрать копию")
                    else:
                        at = (round((rect.left + rect.right) / 2 + (point.x - 395) * scale),
                              round((rect.top + rect.bottom) / 2 + (225 - point.y) * scale))
                        if number == 3:
                            status(screen, "Масштаб: 100 %.")
                            mouse.scroll(coords=at, wheel_dist=1)
                            status(screen, "Масштаб: 125 %.")
                            dragged = (at[0] - 82, at[1] - 24)
                            mouse.press(button="middle", coords=at)
                            mouse.move(coords=dragged)
                            mouse.release(button="middle", coords=dragged)
                            mouse.click(coords=dragged)
                            status(screen, f"Размещение №{number}. Источник №{number} ({source.name}).")
                            click(screen, "Вписать лист")
                            status(screen, "Масштаб: 100 %.")
                            print("GUI original DXF layout zoom PASS: anchored wheel, middle drag, correct hit, fit")
                        mouse.click(coords=at)
                    status(screen, f"Размещение №{number}. Источник №{number} ({source.name}).")
                    if number == 2:
                        print("GUI original DXF copy keyboard PASS: cancel preserves old selection and keyboard selects copy 2")
                    click(screen, "Показать только эту копию")
                    focus_status = f"Только размещение №{number}: {rings} из 40 колец на листе."
                    status(screen, focus_status)
                    if number == 1:
                        from PIL import Image

                        snapshot = directory / "three-dxf-layout-view.png"
                        if snapshot.exists():
                            raise RuntimeError("Unexpected pre-existing GUI image destination")
                        title = "Сохранить снимок экранной раскладки"
                        click(screen, "Сохранить снимок PNG")
                        choose_dxf(windows, wait, title, snapshot, key="{ESC}")
                        status(screen, "Сохранение снимка отменено.")
                        if snapshot.exists():
                            raise RuntimeError("Cancelling the image created a file")
                        click(screen, "Сохранить снимок PNG")
                        choose_dxf(windows, wait, title, snapshot)
                        status(screen, "Снимок раскладки сохранён:")
                        status(screen, focus_status)
                        if list(directory.glob(".aicutpro-screen-*.tmp")):
                            raise RuntimeError("Saving PNG left a temporary file")
                        with Image.open(snapshot) as image:
                            if image.format != "PNG" or image.size != (1200, 820):
                                raise RuntimeError("Screen snapshot is not the expected bounded PNG")
                            rgb = image.convert("RGB")
                            scale_png = min(1088 / 790, 600 / 450)
                            left_png = (1200 - 790 * scale_png) / 2
                            top_png = 137 + (600 - 450 * scale_png) / 2
                            for copy in audit["CopyLayout"]["Copies"]:
                                crop = rgb.crop((round(left_png + copy["MinX"] * scale_png) - 2,
                                                 round(top_png + (450 - copy["MaxY"]) * scale_png) - 2,
                                                 round(left_png + copy["MaxX"] * scale_png) + 2,
                                                 round(top_png + (450 - copy["MinY"]) * scale_png) + 2))
                                pixels = list(crop.getdata())
                                if not any(r < 130 and g > 170 and b > 195 for r, g, b in pixels):
                                    raise RuntimeError(f"No material ring in PNG for copy {copy['Number']}")
                                if not any(r > 185 and 90 < g < 185 and b > 145 for r, g, b in pixels):
                                    raise RuntimeError(f"No cutout in PNG for copy {copy['Number']}")
                        print("GUI original DXF layout PNG PASS: cancel, whole sheet while focused, three material and cutout regions")
                    click(screen, "Вернуть всю раскладку")
                    status(screen, "На экране: 40 из 40 колец.")
                click(screen, "Сравнить размеры листа")
                comparison = wait(lambda: next((w for w in windows()
                                  if "Сравнение листов" in w.window_text()), None), "sheet comparison")
                status(comparison, "Текущий лист 790 × 450 мм. Размещений: 3;")
                width_box = wait(lambda: next((c for c in comparison.descendants(control_type="Edit")
                                 if c.element_info.automation_id == "DxfCompareSheetWidth"), None),
                                 "alternate sheet width")
                width_box.iface_value.SetValue("0")
                click(comparison, "Проверить другой лист")
                status(comparison, "Введите два положительных размера")
                width_box.iface_value.SetValue("760")
                click(comparison, "Проверить другой лист")
                status(comparison, "Другой лист 760 × 450 мм. Раскладка отклонена.")
                status(comparison, "Текущий лист 790 × 450 мм. Размещений: 3;")
                width_box.iface_value.SetValue("100000")
                click(comparison, "Проверить другой лист")
                status(comparison, "Лист выходит за границы текущего виртуального стола.")
                width_box.iface_value.SetValue("790")
                height_box = wait(lambda: next((c for c in comparison.descendants(control_type="Edit")
                                  if c.element_info.automation_id == "DxfCompareSheetHeight"), None),
                                  "alternate sheet height")
                height_box.iface_value.SetValue("460")
                click(comparison, "Проверить другой лист")
                status(comparison, "Другой лист 790 × 460 мм. Размещений: 3;")
                click(comparison, "Закрыть сравнение")
                status(screen, "На экране: 40 из 40 колец.")
                print("GUI original DXF sheet comparison PASS: baseline retained, invalid dimensions, narrow refusal")
                click(screen, "Закрыть контуры")
                wait(lambda: screen_now() is None, "original layout closed")
                set_sheet(760, 450)
                pick(*real_files)
                status(main, "Экранная раскладка DXF отклонена.")
                if screen_now() is not None or any(f.read_bytes() != originals[f] for f in real_files):
                    raise RuntimeError("Refusal displayed a partial layout or changed an original")
                print("GUI original DXF copy focus PASS: three pinned sources, 11/12/17 rings, narrow sheet refused")
                return

            set_sheet(110, 110)
            pick(*free_files)
            screen = wait(screen_now, "free-rectangle fallback")
            status(screen, "Запасная раскладка по свободным прямоугольникам. Номера DXF сохранены.")
            status(screen, "Материальные контуры: 3; вырезы: 3.")
            status(screen, "Габарит всей раскладки: 100 × 100 мм.")
            status(screen, "Поля и зазоры 5 мм.")
            status(screen, "Без поворота; это не технологические параметры.")
            for source in free_files:
                status(screen, source.name)
            click(screen, "Закрыть контуры")
            wait(lambda: screen_now() is None, "free-rectangle screen closed")
            set_sheet(109, 110)
            pick(*free_files)
            status(main, "Экранная раскладка DXF отклонена.")
            if screen_now() is not None or any(p.read_bytes() != content for p, content in originals.items()):
                raise RuntimeError("Fallback showed a partial layout or changed an input")
            print("GUI DXF display free rectangles PASS: three native inputs and holes, exact gap, full refusal")
            field = by_id(main, "Edit", "DxfDisplayClearanceBox")
            field.iface_value.SetValue("4")
            pick(*free_files)
            screen = wait(screen_now, "free-rectangle fallback with requested clearance")
            status(screen, "Поля и зазоры 4 мм.")
            status(screen, "Материальные контуры: 3; вырезы: 3.")
            click(screen, "Сравнить размеры листа")
            comparison = wait(lambda: next((w for w in windows()
                              if "Сравнение листов" in w.window_text()), None), "custom clearance comparison")
            status(comparison, "Текущий лист 109 × 110 мм. Размещений: 3;")
            width_box = by_id(comparison, "Edit", "DxfCompareSheetWidth")
            width_box.iface_value.SetValue("106")
            click(comparison, "Проверить другой лист")
            status(comparison, "Другой лист 106 × 110 мм. Раскладка отклонена.")
            width_box.iface_value.SetValue("108")
            click(comparison, "Проверить другой лист")
            status(comparison, "Другой лист 108 × 110 мм. Размещений: 3;")
            status(comparison, "экранные поля и зазоры: 4 мм.")
            click(comparison, "Закрыть сравнение")
            status(screen, "Материальные контуры: 3; вырезы: 3.")
            click(screen, "Закрыть контуры")
            wait(lambda: screen_now() is None, "custom batch screen closed")
            if any(path.read_bytes() != content for path, content in originals.items()):
                raise RuntimeError("Measured batch clearance changed an input")
            print("GUI DXF batch clearance comparison PASS: same 4 mm, full refusal, unchanged drawings")
            return
        if height_rows:
            for automation_id, value in (("SheetWidthBox", "1150"), ("SheetHeightBox", "1050")):
                edit = wait(lambda: next((c for c in main.descendants(control_type="Edit")
                                         if c.element_info.automation_id == automation_id), None), automation_id)
                edit.iface_value.SetValue(value)
            click(main, "Применить размеры")
            status(main, "Размеры стола и листа обновлены")
            pick(*height_files)
            screen = wait(screen_now, "height-ordered batch")
            status(screen, "Ряды подобраны по высоте. Номера DXF сохранены.")
            status(screen, "Источников: 4; размещений: 4.")
            status(screen, "Материальные контуры: 4; вырезы: 4.")
            wait(lambda: any(
                "Доля площади деталей на листе: 62.00 %" in t.window_text().replace(",", ".")
                for t in screen.descendants(control_type="Text")), "62.00% net material share")
            status(screen, "Габарит всей раскладки: 1005 × 905 мм.")
            status(screen, "Без учёта реза; остаток не рассчитан.")
            status(screen, "Без CAM и команд станку.")
            for source in height_files:
                status(screen, source.name)
            from pywinauto import mouse
            prompt = "Нажмите на материал детали, чтобы посмотреть её параметры."
            status(screen, prompt)
            click(screen, "Показать все")

            def point_on_sheet(x, y):
                canvas = wait(lambda: next((c for c in screen.descendants()
                                            if c.element_info.automation_id == "DxfScreenDrawing"), None),
                              "read-only layout drawing")
                bounds = canvas.rectangle()
                scale = min((bounds.width() - 36) / 1150, (bounds.height() - 36) / 1050)
                return (round((bounds.left + bounds.right) / 2 + (x - 575) * scale),
                        round((bounds.top + bounds.bottom) / 2 + (525 - y) * scale))

            mouse.click(coords=point_on_sheet(320, 810))
            status(screen, "Размещение №1. Источник №1 (height-1.dxf).")
            status(screen, "Габарит 500 × 200 мм. Контуры: 1; вырезы: 1; поворот 0°.")
            status(screen, "Круглые: Ø60 × 1.")
            click(screen, "Все диаметры")
            detail = wait(lambda: next((w for w in windows()
                                        if "Диаметры круглых вырезов" in w.window_text()), None),
                          "diameter detail dialog")
            status(detail, "Размещение №1. Диаметры из геометрии DXF, мм.")
            wait(lambda: any("Ø60 × 1" in row.window_text() or
                             any("Ø60 × 1" in t.window_text() for t in row.descendants(control_type="Text"))
                             for row in detail.descendants(control_type="ListItem")), "full diameter group")
            click(detail, "Закрыть диаметры")
            wait(lambda: not any("Диаметры круглых вырезов" in w.window_text() for w in windows()),
                 "diameter detail closed")
            print("GUI DXF display cutout diameters PASS: exact compact group, details and return")
            click(screen, "Центры отверстий")
            centers = wait(lambda: next((w for w in windows()
                                          if "Центры круглых отверстий" in w.window_text()), None), "cutout centers dialog")
            status(centers, "от левого нижнего угла экранного листа")
            status(centers, "Первый центр: X 115; Y 810 мм.")
            status(centers, "От края отверстия до окружающего контура детали: 70 мм.")
            status(centers, "только одно аналитически круглое отверстие")
            hole_report = directory / "height-hole-inspection.txt"
            hole_title = "Сохранить измерения круглых отверстий"
            click(centers, "Сохранить измерения отверстий")
            choose_dxf(windows, wait, hole_title, hole_report, key="{ESC}")
            status(centers, "Сохранение измерений отменено.")
            if hole_report.exists():
                raise RuntimeError("Cancel created a hole inspection file")
            click(centers, "Сохранить измерения отверстий")
            choose_dxf(windows, wait, hole_title, hole_report)
            status(centers, "Измерения сохранены:")
            measurements = hole_report.read_text(encoding="utf-8")
            if ("Второе отверстие" in measurements or not all(mark in measurements for mark in
                    ("Размещение №1", "диаметр 60 мм", "X 115; Y 810 мм.", "70 мм.", "Не координаты станка"))):
                raise RuntimeError("TXT report differs from the selected hole")
            print("GUI DXF hole inspection TXT PASS: native cancel and exact selected hole")
            click(centers, "Закрыть центры")
            wait(lambda: not any("Центры круглых отверстий" in w.window_text() for w in windows()), "centers closed")
            print("GUI DXF display cutout centers PASS: verified sheet coordinates and single-hole state")
            mouse.click(coords=point_on_sheet(115, 810))
            status(screen, prompt)
            mouse.click(coords=point_on_sheet(700, 810))
            status(screen, "Размещение №4. Источник №4 (height-4.dxf).")
            click(screen, "Сначала")
            status(screen, prompt)
            status(screen, "На экране: 0 из 8 колец.")
            print("GUI DXF display part inspection PASS: two named placements, hole clears, playback clears")
            report = directory / "height-screen-report.txt"
            if report.exists():
                raise RuntimeError("Unexpected pre-existing GUI report destination")
            title = "Сохранить отчёт экранной раскладки"
            click(screen, "Сохранить отчёт раскладки")
            choose_dxf(windows, wait, title, report, key="{ESC}")
            status(screen, "Сохранение отчёта отменено.")
            if report.exists():
                raise RuntimeError("Cancelling the report created a file")
            click(screen, "Сохранить отчёт раскладки")
            choose_dxf(windows, wait, title, report)
            status(screen, "Отчёт раскладки сохранён:")
            content = report.read_text(encoding="utf-8")
            for marker in ("Доля площади деталей на листе: 62.003335 %",
                           "Габарит всей раскладки: 1005 × 905 мм",
                           "Размещений: 4", "вырезы 1", "Нет команд станку.",
                           *(source.name for source in height_files)):
                if marker not in content:
                    raise RuntimeError(f"Screen report missing {marker!r}: {content}")
            click(screen, "Закрыть контуры")
            wait(lambda: screen_now() is None, "height-ordered batch closed")
            if any(path.read_bytes() != original for path, original in originals.items()):
                raise RuntimeError("Height-ordered screen changed an input")
            print("GUI DXF display height rows PASS: compact batch, original IDs, four holes, inputs unchanged; sheet metrics PASS; native TXT report and cancel PASS")
            return
        pick(a, b)
        screen = wait(screen_now, "batch preview")
        status(screen, "Источников: 2; размещений: 2")
        status(screen, "batch-a.dxf")
        status(screen, "batch-b.dxf")
        status(screen, "Материальные контуры: 2; вырезы: 2.")
        click(screen, "Закрыть контуры")
        wait(lambda: screen_now() is None, "batch preview closed")
        pick(a, broken)
        status(main, "Экранная раскладка DXF отклонена.")
        if screen_now() is not None:
            raise RuntimeError("Batch showed a partial preview after parsing a foreign file")
        click(main, "Экранные контуры DXF")
        original_screen = wait(screen_now, "original active drawing")
        status(original_screen, "Материальные контуры: 1; вырезы: 1.")
        click(original_screen, "Закрыть контуры")
        if any(p.read_bytes() != content for p, content in originals.items()):
            raise RuntimeError("Read-only batch altered input bytes")
        print("GUI DXF display batch PASS: native multiple selection, separate sources, atomic refusal")
    finally:
        proc.terminate()
        try:
            proc.wait(timeout=5)
        except subprocess.TimeoutExpired:
            proc.kill()


def probe_native_dxf_roundtrip(executable):
    """Edit a CAD-N hole and use actual Windows Save and Open dialogs."""
    source = (pathlib.Path(__file__).resolve().parent / "fixtures" / "cad-n"
              / "02_rectangle_with_hole.dxf")
    original = source.read_bytes()
    target = (pathlib.Path.cwd() / "dist" / "native_edited_profile.dxf").resolve()
    target.unlink(missing_ok=True)
    proc = show_tools([str(executable), "--open-dxf", str(source)], cwd=executable.parent)

    def await_value(check, label):
        for _ in range(45):
            value = check()
            if value:
                return value
            if proc.poll() is not None:
                break
            time.sleep(0.2)
        raise RuntimeError("DXF native round trip GUI: missing " + label)

    def windows():
        roots = [w for w in Desktop(backend="uia").windows(process=proc.pid, visible_only=True)
                 if w.process_id() == proc.pid and w.is_visible()]
        return roots + [w for root in roots for w in root.descendants(control_type="Window")
                        if w.process_id() == proc.pid and w.is_visible()]

    def click(win, label):
        await_value(lambda: next((b for b in win.descendants(control_type="Button")
                                  if b.window_text() == label), None), label).iface_invoke.Invoke()

    def status(win, fragment):
        await_value(lambda: any(fragment in t.window_text().replace(",", ".")
                                for t in win.descendants(control_type="Text")), fragment)

    def picker(title, action):
        dialog = await_value(lambda: next((w for w in windows() if w.window_text() == title), None),
                             "native dialog: " + title)
        field = await_value(lambda: next((e for e in dialog.descendants(control_type="Edit")
                                         if e.is_visible() and e.is_enabled()
                                         and (e.element_info.automation_id in ("1148", "1001")
                                              or "file name" in e.window_text().lower())), None),
                            "native filename")
        field.set_focus()
        field.type_keys("^a", set_foreground=True)
        field.type_keys(str(target), with_spaces=True, pause=0.01, set_foreground=True)
        if field.iface_value.CurrentValue != str(target):
            raise RuntimeError("Native DXF dialog did not receive the exact filename")
        field.type_keys(action, set_foreground=True)
        await_value(lambda: not any(w.window_text() == title for w in windows()), "dialog closed")

    try:
        main = await_value(lambda: next((w for w in windows()
                                        if w.window_text().startswith("AI CutPro")), None), "main window")
        status(main, "DXF:")
        center_x = await_value(lambda: next((box for box in main.descendants(control_type="Edit")
                                             if box.element_info.automation_id == "HoleCenterXBox"), None),
                               "CIRCLE center X field")
        for x, reason in (("90", "касается или пересекает проверенный контур"),
                          ("120", "меняет принадлежность отверстия")):
            center_x.iface_value.SetValue(x)
            await_value(lambda: center_x.iface_value.CurrentValue == x, "invalid CIRCLE center X")
            click(main, "Изменить круглое отверстие (предпросмотр)")
            status(main, "Изменение отверстия отклонено: GEO-3004.")
            status(main, reason)
            click(main, "Диагностика DXF (все замечания)")
            report = await_value(lambda: next((w for w in windows()
                if "Диагностика DXF" in w.window_text()), None), "CIRCLE placement report")
            status(report, "Исходная CIRCLE №1: центр (50; 50) мм. Ø30 мм.")
            status(report, f"Предложено: центр ({x}; 50) мм. Ø20 мм. Изменение не применено.")
            status(report, "Автоматическая коррекция не выполнялась.")
            click(report, "Закрыть")
            await_value(lambda: not any("Диагностика DXF" in w.window_text() for w in windows()),
                        "CIRCLE placement report closed")
            click(main, "Отменить изменение")
            status(main, "Нет изменений DXF для отмены")
        if source.read_bytes() != original:
            raise RuntimeError("Rejected CIRCLE placement modified the source")
        print("GUI DXF circular edit diagnostics PASS: tangent and outside rejected with original dimensions")
        center_x.iface_value.SetValue("50")
        await_value(lambda: center_x.iface_value.CurrentValue == "50", "new center X")
        click(main, "Изменить круглое отверстие (предпросмотр)")
        status(main, "Ø20 мм; чистая площадь 9685.841 мм².")
        click(main, "Отменить изменение")
        status(main, "Изменение отменено")
        click(main, "Повторить изменение")
        status(main, "Изменение повторено")

        click(main, "Сохранить проверенные контуры DXF")
        picker("Сохранить аналитические DXF-контуры", "{ESC}")
        status(main, "Сохранение DXF отменено")
        if target.exists():
            raise RuntimeError("Cancelling native DXF Save created a file")
        click(main, "Сохранить проверенные контуры DXF")
        picker("Сохранить аналитические DXF-контуры", "{ENTER}")
        status(main, "DXF сохранён: 2 контур(ов).")
        if not target.is_file() or source.read_bytes() != original:
            raise RuntimeError("Save did not create a separate DXF or touched the source")

        click(main, "Открыть DXF (предпросмотр)")
        picker("Открыть DXF для просмотра", "{ENTER}")
        status(main, "Аналитическая вложенность: 2 контур(ов). площадь с учётом внутренних контуров 9685.841 мм².")
        click(main, "Отменить изменение")
        status(main, "Нет изменений DXF для отмены")
        if source.read_bytes() != original:
            raise RuntimeError("Native DXF round trip changed the original")
        print("GUI native edited DXF round trip PASS: cancel, separate file, reopened rings and area")
    finally:
        proc.terminate()
        try:
            proc.wait(timeout=5)
        except subprocess.TimeoutExpired:
            proc.kill()


def probe_open_contour_layer(executable):
    """A real open LINE in a known DXF layer must identify that layer."""
    path = pathlib.Path.cwd() / "dist" / "gui_open_contour_layer.dxf"
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(
        "0\nSECTION\n2\nHEADER\n9\n$INSUNITS\n70\n4\n0\nENDSEC\n"
        "0\nSECTION\n2\nENTITIES\n0\nLINE\n8\nCUT_TEST\n"
        "10\n0\n20\n0\n11\n100\n21\n0\n0\nENDSEC\n0\nEOF\n",
        encoding="ascii")
    launched = show_tools([str(executable), "--open-dxf", str(path)],
                                cwd=executable.parent)
    try:
        app = None
        for _ in range(40):
            if launched.poll() is not None:
                raise RuntimeError("AI CutPro closed before open-contour inspection")
            matches = [w for w in Desktop(backend="uia").windows()
                       if w.process_id() == launched.pid
                       and "AI CutPro" in w.window_text()]
            if matches:
                app = matches[0]
                break
            time.sleep(0.25)
        if app is None:
            raise RuntimeError("Open-contour DXF GUI not found")
        for _ in range(30):
            texts = [x.window_text() for x in app.descendants(control_type="Text")]
            if any("GEO-3001" in t for t in texts):
                break
            time.sleep(0.25)
        else:
            raise RuntimeError("Open contour did not produce GEO-3001")
        buttons = [b for b in app.descendants(control_type="Button")
                   if b.window_text() == "Диагностика DXF (все замечания)"]
        if len(buttons) != 1:
            raise RuntimeError("Diagnostics button not found on open-contour GUI")
        buttons[0].iface_invoke.Invoke()
        report = None
        for _ in range(30):
            matches = [w for w in Desktop(backend="uia").windows()
                       if w.process_id() == launched.pid
                       and "Диагностика DXF" in w.window_text()]
            if matches:
                report = matches[0]
                break
            time.sleep(0.25)
        if report is None:
            raise RuntimeError("Open contour diagnostic window missing")
        items = [x for x in report.descendants(control_type="ListItem")
                 if "GEO-3001" in x.window_text() and "CUT_TEST" in x.window_text()]
        if len(items) != 1:
            raise RuntimeError("Report missing layer-specific GEO-3001 list item")
        # Select the matching issue first; details describe the selected entry.
        items[0].iface_selection_item.Select()
        for _ in range(15):
            texts = [x.window_text() for x in report.descendants(control_type="Text")]
            if any("Слой: CUT_TEST" in t for t in texts):
                break
            time.sleep(0.2)
        else:
            raise RuntimeError("Confirmed layer not displayed after selecting finding")
        if not any("Координаты проблемы: не определены" in t for t in texts):
            raise RuntimeError("Unconfirmed coordinates not explicitly marked unknown")
        locate = next(b for b in report.descendants(control_type="Button")
                      if b.window_text() == "Показать точный дубль на чертеже")
        if locate.is_enabled():
            raise RuntimeError("Unknown coordinates must not enable drawing highlight")
        report.close()
        print("GUI layer diagnosis PASS: GEO-3001, CUT_TEST and unknown coordinates")
    finally:
        launched.terminate()
        try:
            launched.wait(timeout=5)
        except subprocess.TimeoutExpired:
            launched.kill()



def probe_native_dxf_refusal(executable, metadata=False, platez_source=None, binary=False):
    """Exercise native DXF Open and the applicable read-only/invalid checks."""
    from windows_dxf_picker import choose_dxf

    directory = (pathlib.Path.cwd() / "dist").resolve()
    directory.mkdir(parents=True, exist_ok=True)
    source = directory / "renamed-pdf.dxf"
    payload = b"%PDF-1.7\n% not a DXF\n"
    if metadata:
        from stage2_manual_kit import metadata_bytes
        source = directory / "metadata-review.dxf"
        payload = metadata_bytes()
    if platez_source is not None:
        from hashlib import sha256
        from fetch_platez_dxf import SHA256

        source = pathlib.Path(platez_source).resolve()
        payload = source.read_bytes()
        if sha256(payload).hexdigest() != SHA256:
            raise RuntimeError("The plate-z native check requires the pinned original bytes")
    elif binary:
        from binary_dxf_control import build_binary_dxf_pair
        ascii_control, source = build_binary_dxf_pair(directory / "binary-dxf-boundary")
        ascii_contents, payload = ascii_control.read_bytes(), source.read_bytes()
    else:
        source.write_bytes(payload)
    proc = show_tools([str(executable)], cwd=executable.parent)

    def wait_for(check, title):
        for _ in range(45):
            result = check()
            if result:
                return result
            if proc.poll() is not None:
                break
            time.sleep(0.2)
        raise RuntimeError("Native DXF refusal check: " + title)

    def windows():
        roots = [w for w in Desktop(backend="uia").windows(process=proc.pid, visible_only=True)
                 if w.process_id() == proc.pid and w.is_visible()]
        return roots + [w for root in roots for w in root.descendants(control_type="Window")
                        if w.process_id() == proc.pid and w.is_visible()]

    def click(owner, title):
        wait_for(lambda: next((b for b in owner.descendants(control_type="Button")
                              if b.window_text() == title and b.is_visible()), None),
                 title).iface_invoke.Invoke()

    def status(owner, *parts):
        wait_for(lambda: any(all(part in t.window_text() for part in parts)
                             for t in owner.descendants(control_type="Text")), " / ".join(parts))

    try:
        main = wait_for(lambda: next((w for w in windows()
                                      if w.window_text().startswith("AI CutPro")), None), "main window")
        click(main, "Открыть DXF (предпросмотр)")
        choose_dxf(windows, wait_for, "Открыть DXF для просмотра", source)
        if platez_source is not None:
            status(main, "Объектов для просмотра: 1; пропущено: 6.")
            click(main, "Добавить круглое отверстие (предпросмотр)")
            status(main, "Добавление отверстия отклонено:", "только для диагностики")
            click(main, "Сохранить проверенные контуры DXF")
            status(main, "Сохранение DXF отклонено:", "Неполный DXF", "только для диагностики")
            if any(w.window_text() == "Сохранить аналитические DXF-контуры" for w in windows()):
                raise RuntimeError("plate-z opened a Save picker after refusing export")
            click(main, "Отменить изменение")
            status(main, "Нет изменений DXF для отмены")
            click(main, "Диагностика DXF (все замечания)")
            report = wait_for(lambda: next((w for w in windows()
                                          if "Диагностика DXF" in w.window_text()), None), "plate-z report")
            item = wait_for(lambda: next((row for row in report.descendants(control_type="ListItem")
                                         if row.window_text().startswith("DXF-2005:")), None), "DXF-2005")
            item.iface_selection_item.Select()
            status(report, "Координаты проблемы: не определены",
                   "проекция на XY не выполнялась")
            if source.read_bytes() != payload:
                raise RuntimeError("The plate-z native check changed the pinned input")
            print("GUI native plate-z diagnostic PASS: preview 1, skipped 6; no edit, Save picker, or Undo")
            return
        if metadata:
            status(main, "Метаданные DXF: диагностика, не редактируется")
            status(main, "Объектов для просмотра: 1; пропущено: 0.")
            click(main, "Добавить круглое отверстие (предпросмотр)")
            status(main, "Добавление отверстия отклонено:", "Метаданные DXF не подтверждены")
            click(main, "Сохранить проверенные контуры DXF")
            status(main, "Сохранение DXF отклонено:", "Метаданные DXF не подтверждены")
            click(main, "Отменить изменение")
            status(main, "Нет изменений DXF для отмены")
            click(main, "Диагностика DXF (все замечания)")
            report = wait_for(lambda: next((w for w in windows()
                                          if "Диагностика DXF" in w.window_text()), None), "metadata report")
            for code, values in (("DXF-1008", ("ANSI_1251", "UTF-16 LE BOM")),
                                 ("DXF-2007", ("AC9999", "$ACADVER"))):
                item = wait_for(lambda: next((row for row in report.descendants(control_type="ListItem")
                                             if row.window_text().startswith(code + ":")), None), code)
                item.iface_selection_item.Select()
                status(report, code, *values, "Координаты проблемы: не определены")
            if any(row.window_text().startswith(("DXF-1005:", "GEO-3099:"))
                   for row in report.descendants(control_type="ListItem")) or source.read_bytes() != payload:
                raise RuntimeError("Metadata review reported missing geometry or changed the source")
            print("GUI native DXF metadata review PASS: two typed issues, no false loss, edits and export blocked")
            return
        if binary:
            status(main, "Не удалось прочитать DXF.", "DXF-1002", "Двоичный")
            click(main, "Добавить круглое отверстие (предпросмотр)")
            status(main, "Добавление отверстия отклонено:")
            click(main, "Сохранить проверенные контуры DXF")
            status(main, "Сохранение DXF отклонено:")
            if any(w.window_text() == "Сохранить аналитические DXF-контуры" for w in windows()):
                raise RuntimeError("The binary DXF opened a Save dialog")
            click(main, "Отменить изменение")
            status(main, "Нет изменений DXF для отмены")
            diagnose = wait_for(lambda: next((b for b in main.descendants(control_type="Button")
                                  if b.element_info.automation_id == "DiagnoseDxfPrefixButton"), None),
                                  "partial-diagnostic native Open")
            diagnose.iface_invoke.Invoke()
            choose_dxf(windows, wait_for, "Диагностика повреждённого DXF", source)
            status(main, "Подтверждённый фрагмент не получен.", "DXF-1002")
            click(main, "Диагностика DXF (все замечания)")
            report = wait_for(lambda: next((w for w in windows()
                                           if "Диагностика DXF" in w.window_text()), None), "binary report")
            status(report, "DXF-1002", "Двоичный или неподдерживаемый формат DXF")
            status(report, "Binary DXF is not supported", "Координаты проблемы: не определены")
            report.close()
            wait_for(lambda: not any("Диагностика DXF" in w.window_text() for w in windows()), "binary report closed")
            click(main, "Открыть DXF (предпросмотр)")
            choose_dxf(windows, wait_for, "Открыть DXF для просмотра", ascii_control)
            status(main, "Геометрия прошла предварительную проверку")
            click(main, "Экранные контуры DXF")
            preview = wait_for(lambda: next((w for w in windows()
                                            if "Экранные контуры DXF" in w.window_text()), None), "ASCII control preview")
            status(preview, "Материальные контуры: 1; вырезы: 1.")
            if source.read_bytes() != payload or ascii_control.read_bytes() != ascii_contents:
                raise RuntimeError("Binary refusal or ASCII control changed an input")
            print("GUI native binary DXF refusal PASS: DXF-1002, no partial/edit/Save, matching ASCII opens unchanged")
            return
        status(main, "Не удалось прочитать DXF.", "DXF-1007", "PDF")
        click(main, "Сохранить проверенные контуры DXF")
        status(main, "Сохранение DXF отклонено:")
        click(main, "Диагностика DXF (все замечания)")
        report = wait_for(lambda: next((w for w in windows()
                                       if "Диагностика DXF" in w.window_text()), None), "diagnostic report")
        status(report, "DXF-1007", "Файл другого формата")
        status(report, "Recognized PDF file signature", "Координаты проблемы: не определены")
        if source.read_bytes() != payload:
            raise RuntimeError("Refusing a renamed PDF changed the source file")
        print("GUI native renamed PDF refusal PASS: DXF-1007, unchanged source, DXF export refused")
    finally:
        proc.terminate()
        try:
            proc.wait(timeout=5)
        except subprocess.TimeoutExpired:
            proc.kill()


def probe_native_m5_base_r2004(executable, source):
    """Native real R2004 tolerance boundary, non-destructive R2018 export and re-open."""
    from hashlib import sha256
    from fetch_m5_base_dxf import SHA256
    from external_corpus_audit import verify_m5_base_pair
    from windows_dxf_picker import choose_dxf

    source = pathlib.Path(source).resolve()
    original = source.read_bytes()
    if sha256(original).hexdigest() != SHA256:
        raise RuntimeError("The M5Stack BaseX GUI probe requires the pinned original")
    output = (pathlib.Path.cwd() / "dist" / "m5-basex-verified-r2018.dxf").resolve()
    output.unlink(missing_ok=True)
    proc = show_tools([str(executable)], cwd=executable.parent)

    def wait_for(check, title):
        for _ in range(55):
            value = check()
            if value:
                return value
            if proc.poll() is not None:
                break
            time.sleep(0.2)
        raise RuntimeError("Original R2004 GUI: missing " + title)

    def windows():
        roots = [w for w in Desktop(backend="uia").windows(process=proc.pid, visible_only=True)
                 if w.process_id() == proc.pid and w.is_visible()]
        return roots + [w for root in roots for w in root.descendants(control_type="Window")
                        if w.process_id() == proc.pid and w.is_visible()]

    def click(owner, title):
        wait_for(lambda: next((b for b in owner.descendants(control_type="Button")
                              if b.window_text() == title and b.is_visible()), None),
                 title).iface_invoke.Invoke()

    def status(owner, *parts):
        wait_for(lambda: any(all(part in t.window_text() for part in parts)
                             for t in owner.descendants(control_type="Text")), " / ".join(parts))

    try:
        main = wait_for(lambda: next((w for w in windows()
                                      if w.window_text().startswith("AI CutPro")), None), "main window")

        def open_dxf(path):
            click(main, "Открыть DXF (предпросмотр)")
            choose_dxf(windows, wait_for, "Открыть DXF для просмотра", path)

        def save():
            click(main, "Сохранить проверенные контуры DXF")

        open_dxf(source)
        status(main, "версия: AC1018", "ANSI_936", "Дуги ARC ещё не допущены")
        save()
        status(main, "Сохранение DXF отклонено:", "GEO-3006", "(LINE), слой «0»",
               "длина ", "мм при допуске", "Геометрия и настройки не изменены.")
        if output.exists() or any(w.window_text() == "Сохранить аналитические DXF-контуры" for w in windows()):
            raise RuntimeError("R2004 short edges were silently accepted at the default join tolerance")

        tolerance = wait_for(lambda: next((edit for edit in main.descendants(control_type="Edit")
                                         if edit.element_info.automation_id == "DxfToleranceBox"), None),
                             "explicit join tolerance input")
        tolerance.iface_value.SetValue("0.001")
        open_dxf(source)
        status(main, "версия: AC1018", "Аналитическая вложенность: 8 контур(ов)")
        save()
        choose_dxf(windows, wait_for, "Сохранить аналитические DXF-контуры", output, "{ESC}")
        status(main, "Сохранение DXF отменено")
        if output.exists():
            raise RuntimeError("Cancelled save created a DXF")
        save()
        choose_dxf(windows, wait_for, "Сохранить аналитические DXF-контуры", output)
        status(main, "DXF сохранён: 8 контур(ов)", output.name)
        verify_m5_base_pair(source, output)
        open_dxf(output)
        status(main, "версия: AC1032", "Аналитическая вложенность: 8 контур(ов)", "Дуги ARC ещё не допущены")
        click(main, "Экранные контуры DXF")
        preview = wait_for(lambda: next((w for w in windows()
                                        if "Экранные контуры DXF" in w.window_text()), None), "R2004 preview")
        status(preview, "Материальные контуры: 2; вырезы: 6.")
        status(preview, "Без CAM и команд станку.")
        if source.read_bytes() != original:
            raise RuntimeError("The original M5Stack drawing was modified")
        print("GUI M5Stack R2004 PASS: default refusal, explicit tolerance, exact separate DXF, 2 shells and 6 holes")
    finally:
        proc.terminate()
        try:
            proc.wait(timeout=5)
        except subprocess.TimeoutExpired:
            proc.kill()


def probe_native_legacy_dxf(executable):
    """Check that the actual old DXF revision does not imply a known scale."""
    from legacy_dxf_control import build_legacy_dxf_pair, verify_legacy_geometry
    from windows_dxf_picker import choose_dxf

    unitless, mm = build_legacy_dxf_pair(pathlib.Path.cwd() / "dist" / "legacy-dxf")
    original_bytes = {p: p.read_bytes() for p in (unitless, mm)}
    output = mm.with_name("r2018-verified-copy.dxf")
    output.unlink(missing_ok=True)
    proc = show_tools([str(executable)], cwd=executable.parent)

    def wait_for(check, title):
        for _ in range(50):
            value = check()
            if value:
                return value
            if proc.poll() is not None:
                break
            time.sleep(0.2)
        raise RuntimeError("Legacy DXF GUI: missing " + title)

    def windows():
        roots = [w for w in Desktop(backend="uia").windows(process=proc.pid, visible_only=True)
                 if w.process_id() == proc.pid and w.is_visible()]
        return roots + [w for root in roots for w in root.descendants(control_type="Window")
                        if w.process_id() == proc.pid and w.is_visible()]

    def click(owner, title):
        wait_for(lambda: next((b for b in owner.descendants(control_type="Button")
                              if b.window_text() == title and b.is_visible()), None),
                 title).iface_invoke.Invoke()

    def status(owner, *parts):
        wait_for(lambda: any(all(part in t.window_text() for part in parts)
                             for t in owner.descendants(control_type="Text")), " / ".join(parts))

    try:
        main = wait_for(lambda: next((w for w in windows()
                                      if w.window_text().startswith("AI CutPro")), None), "main window")

        def open_dxf(path):
            click(main, "Открыть DXF (предпросмотр)")
            choose_dxf(windows, wait_for, "Открыть DXF для просмотра", path)

        def save_dxf():
            click(main, "Сохранить проверенные контуры DXF")

        open_dxf(unitless)
        status(main, "версия: AC1009", "DXF: проверка геометрии НЕ пройдена",
               "Единицы DXF не подтверждены как миллиметры")
        save_dxf()
        status(main, "Сохранение DXF отклонено:")
        if any(w.window_text() == "Сохранить аналитические DXF-контуры" for w in windows()):
            raise RuntimeError("Unitless R12 opened a verified Save picker")
        if output.exists():
            raise RuntimeError("Unitless R12 produced a verified output")

        open_dxf(mm)
        status(main, "версия: AC1018", "Геометрия прошла предварительную проверку", "100 × 80 мм")
        save_dxf()
        choose_dxf(windows, wait_for, "Сохранить аналитические DXF-контуры", output, "{ESC}")
        status(main, "Сохранение DXF отменено")
        if output.exists():
            raise RuntimeError("Cancelled Save created a file")
        save_dxf()
        choose_dxf(windows, wait_for, "Сохранить аналитические DXF-контуры", output)
        status(main, "DXF сохранён:", output.name)
        verify_legacy_geometry(output, "AC1032", 4, exported=True)
        open_dxf(output)
        # Exact analytic geometry reopens, but ARC still blocks the separate
        # technology preflight; export never upgrades that gate.
        status(main, "версия: AC1032", "100 × 80 мм", "Аналитическая вложенность: 2 контур(ов)")
        status(main, "DXF: проверка геометрии НЕ пройдена", "Дуги ARC ещё не допущены")
        click(main, "Экранные контуры DXF")
        preview = wait_for(lambda: next((w for w in windows()
                                        if "Экранные контуры DXF" in w.window_text()), None), "legacy preview")
        status(preview, "Материальные контуры: 1; вырезы: 1.")
        if any(path.read_bytes() != content for path, content in original_bytes.items()):
            raise RuntimeError("The original legacy DXF was modified")
        print("GUI native legacy DXF PASS: R12 no inferred scale; R2004 exact R2018 Save and reopen")
    finally:
        proc.terminate()
        try:
            proc.wait(timeout=5)
        except subprocess.TimeoutExpired:
            proc.kill()


def probe_ambiguous_dxf_header(executable, units=False):
    """The actual import must not display decoded contours from conflicting metadata."""
    code, key = ("DXF-2002", "$INSUNITS") if units else ("DXF-1006", "$ACADVER")
    conflict = (["9", key, "70", "4", "9", key, "70", "4"] if units else
                ["9", key, "1", "AC1015", "9", key, "1", "AC1032"])
    source = (pathlib.Path.cwd() / "dist" / f"ambiguous-{code}.dxf").resolve()
    body = ["0", "SECTION", "2", "HEADER"] + conflict + ["0", "ENDSEC",
            "0", "SECTION", "2", "ENTITIES",
            "0", "LINE", "8", "NORMAL", "10", "0", "20", "0", "11", "100", "21", "50",
            "0", "ENDSEC", "0", "EOF"]
    source.write_text("\n".join(body) + "\n", encoding="ascii")
    original = source.read_bytes()
    proc = show_tools([str(executable), "--open-dxf", str(source)], cwd=executable.parent)

    def await_value(check, label):
        for _ in range(35):
            value = check()
            if value:
                return value
            if proc.poll() is not None:
                break
            time.sleep(0.2)
        raise RuntimeError("Ambiguous DXF header GUI: missing " + label)

    def find_window(title):
        return next((w for w in Desktop(backend="uia").windows(process=proc.pid, visible_only=True)
                     if w.process_id() == proc.pid and w.is_visible()
                     and title in w.window_text()), None)

    def labels(win):
        return [t.window_text() for t in win.descendants(control_type="Text")]

    try:
        main = await_value(lambda: find_window("AI CutPro"), "main window")
        await_value(lambda: any("Не удалось прочитать DXF" in t and code in t
                                for t in labels(main)), f"{code} import refusal")
        next(b for b in main.descendants(control_type="Button")
             if b.window_text() == "Диагностика DXF (все замечания)").iface_invoke.Invoke()
        report = await_value(lambda: find_window("Диагностика DXF"), "diagnostic report")
        await_value(lambda: any(code in t and key in t and (units or "HEADER" in t)
                                for t in labels(report)), "exact conflict details")
        if source.read_bytes() != original:
            raise RuntimeError("Ambiguous header probe modified source DXF")
        if units:
            print("GUI invalid DXF units PASS: DXF-2002 refuses duplicate INSUNITS")
        else:
            print("GUI ambiguous DXF HEADER PASS: DXF-1006 and exact ACADVER conflict")
    finally:
        proc.terminate()
        try:
            proc.wait(timeout=5)
        except subprocess.TimeoutExpired:
            proc.kill()


def probe_exact_line_repair(executable, native_roundtrip=False):
    target = (pathlib.Path.cwd() / "dist" / "exact_line_repair.dxf").resolve()
    pairs = ["0", "SECTION", "2", "HEADER", "9", "$INSUNITS", "70", "4",
             "0", "ENDSEC", "0", "SECTION", "2", "ENTITIES"]
    edges = [(10, 10, 190, 10), (190, 10, 190, 120),
             (190, 120, 10, 120), (10, 120, 10, 10)]
    for x, y, xx, yy in edges + [(190, 10, 10, 10)]:
        pairs += ["0", "LINE", "8", "CUT", "10", str(x), "20", str(y),
                  "11", str(xx), "21", str(yy)]
    pairs += ["0", "ENDSEC", "0", "EOF"]
    target.write_text("\n".join(pairs) + "\n", encoding="ascii")
    original = target.read_bytes()
    proc = show_tools([str(executable), "--open-dxf", str(target)],
                            cwd=executable.parent)

    def wait_for(check, label):
        for _ in range(40):
            value = check()
            if value:
                return value
            if proc.poll() is not None:
                break
            time.sleep(0.2)
        raise RuntimeError("Exact LINE repair GUI: missing " + label)

    def windows():
        return [w for w in Desktop(backend="uia").windows(process=proc.pid, visible_only=True)
                if w.process_id() == proc.pid and w.is_visible()]

    def button(win, label):
        return next((b for b in win.descendants(control_type="Button")
                     if b.window_text() == label), None)

    def click(win, label):
        wait_for(lambda: button(win, label), label).iface_invoke.Invoke()

    def status(win, fragment):
        wait_for(lambda: any(fragment in t.window_text()
                             for t in win.descendants(control_type="Text")), fragment)

    try:
        main = wait_for(lambda: next((w for w in windows()
                                      if "AI CutPro" in w.window_text()), None), "main window")
        status(main, "DXF: проверка геометрии НЕ пройдена")

        click(main, "Диагностика DXF (все замечания)")
        report = wait_for(lambda: next((w for w in windows()
                                       if "Диагностика DXF" in w.window_text()), None), "DXF report")
        known = wait_for(lambda: next((item for item in report.descendants(control_type="ListItem")
                                      if "GEO-3002: LINE №1 и №5 (CUT)" in item.window_text()), None),
                         "exact duplicate diagnostic and object numbers")
        known.iface_selection_item.Select()
        status(report, "Координаты проблемы: (10; 10) → (190; 10) мм; LINE №1 и №5.")
        click(report, "Показать точный дубль на чертеже")
        wait_for(lambda: not any("Диагностика DXF" in w.window_text() for w in windows()),
                 "diagnostic report closed before drawing preview")
        status(main, "На чертеже выделены совпадающие LINE №1 и №5.")
        def drawn_highlight():
            colors = main.capture_as_image().convert("RGB").getcolors(maxcolors=2_000_000)
            return colors is not None and any(count >= 20 and rgb == (246, 98, 196)
                                              for count, rgb in colors)
        wait_for(drawn_highlight, "rendered magenta highlight on the actual canvas")
        click(main, "Отменить изменение")
        status(main, "Нет изменений DXF для отмены")
        print("GUI exact LINE diagnostic anchor PASS: known coordinates, rendered highlight, no edit")

        def proposal():
            click(main, "Проверить точные дубли LINE")
            dialog = wait_for(lambda: next((w for w in windows() + main.descendants(control_type="Window")
                                            if w.is_visible() and "Точные дубли LINE" in w.window_text()), None),
                              "repair confirmation dialog")
            status(dialog, "Можно удалить точных дублей LINE: 1")
            status(dialog, "Отрезков до: 5; после: 4")
            wait_for(lambda: any("Слой CUT: удалить №5 (190; 10) → (10; 10);" in row.window_text()
                                 and "оставить №1 (10; 10) → (190; 10)" in row.window_text()
                                 for row in dialog.descendants(control_type="ListItem")),
                     "exact removed and preserved LINE coordinates")
            return dialog

        click(proposal(), "Оставить без изменений")
        status(main, "Удаление дублей отменено")
        click(main, "Отменить изменение")
        status(main, "Нет изменений DXF для отмены")
        click(proposal(), "Удалить точные дубли")
        status(main, "Удалено точных дублей LINE: 1")
        click(main, "Отменить изменение")
        status(main, "Изменение отменено")
        if native_roundtrip:
            click(main, "Сохранить проверенные контуры DXF")
            status(main, "Сохранение DXF отклонено:")
            if any(w.window_text() == "Сохранить аналитические DXF-контуры"
                   for w in windows() + main.descendants(control_type="Window")):
                raise RuntimeError("The restored duplicate unexpectedly opened a Save picker")
        click(main, "Повторить изменение")
        status(main, "Изменение повторено")
        click(main, "Проверить точные дубли LINE")
        status(main, "Точных дубликатов LINE на одном слое не найдено")
        if target.read_bytes() != original:
            raise RuntimeError("Exact LINE repair modified the original")
        print("GUI exact LINE repair PASS: cancel/apply/Undo/Redo and original unchanged")
        print("GUI LINE repair impact PASS: exact coordinates, identities and before/after counts")
        if native_roundtrip:
            import ezdxf
            from windows_dxf_picker import choose_dxf

            output = target.with_name("exact-line-repair-output.dxf")
            output.unlink(missing_ok=True)

            def owned_windows():
                roots = windows()
                return roots + [w for root in roots for w in root.descendants(control_type="Window")
                                if w.process_id() == proc.pid and w.is_visible()]

            click(main, "Сохранить проверенные контуры DXF")
            choose_dxf(owned_windows, wait_for, "Сохранить аналитические DXF-контуры", output, "{ESC}")
            status(main, "Сохранение DXF отменено")
            if output.exists():
                raise RuntimeError("Cancel created a repaired DXF")
            click(main, "Сохранить проверенные контуры DXF")
            choose_dxf(owned_windows, wait_for, "Сохранить аналитические DXF-контуры", output)
            status(main, "DXF сохранён: 1 контур(ов), площадь 19800 мм².")
            status(main, "Файл: " + output.name + ".")
            readback = ezdxf.readfile(output)
            model = tuple(readback.modelspace())
            if (readback.dxfversion != "AC1032" or readback.units != 4 or len(model) != len(edges)
                    or any(e.dxftype() != "LINE" for e in model)):
                raise RuntimeError("Expected exactly four LINE in a separate millimetre R2018 drawing")
            expected = {tuple(sorted(((x, y, 0), (xx, yy, 0)))) for x, y, xx, yy in edges}
            actual = {tuple(sorted((tuple(e.dxf.start), tuple(e.dxf.end)))) for e in model}
            if actual != expected:
                raise RuntimeError("Duplicate repair did not preserve the exact four source boundaries")
            click(main, "Открыть DXF (предпросмотр)")
            choose_dxf(owned_windows, wait_for, "Открыть DXF для просмотра", output)
            status(main, "Аналитическая вложенность: 1 контур(ов), площадь с учётом внутренних контуров 19800 мм².")
            click(main, "Отменить изменение")
            status(main, "Нет изменений DXF для отмены")
            if target.read_bytes() != original:
                raise RuntimeError("Native Save or Open modified the duplicate-bearing source")
            print("GUI native duplicate LINE repair PASS: exact four edges, Undo refusal, Save and reopen")
    finally:
        proc.terminate()
        try:
            proc.wait(timeout=5)
        except subprocess.TimeoutExpired:
            proc.kill()


def probe_line_crossing(executable):
    target = (pathlib.Path.cwd() / "dist" / "line_crossing.dxf").resolve()
    target.parent.mkdir(parents=True, exist_ok=True)
    records = ["0", "SECTION", "2", "HEADER", "9", "$INSUNITS", "70", "4", "0", "ENDSEC",
               "0", "SECTION", "2", "ENTITIES"]
    vertices = [(10, 10), (110, 110), (10, 110), (110, 10)]
    for (x, y), (xx, yy) in zip(vertices, vertices[1:] + vertices[:1]):
        records += ["0", "LINE", "8", "OUTER", "10", str(x), "20", str(y), "11", str(xx), "21", str(yy)]
    records += ["0", "ENDSEC", "0", "EOF"]
    payload = ("\n".join(records) + "\n").encode("ascii")
    target.write_bytes(payload)
    proc = show_tools([str(executable), "--open-dxf", str(target)], cwd=executable.parent)

    def wait_for(check, label):
        for _ in range(35):
            if found := check():
                return found
            if proc.poll() is not None:
                break
            time.sleep(0.2)
        raise RuntimeError("Single LINE crossing GUI: missing " + label)

    def windows():
        return [w for w in Desktop(backend="uia").windows(process=proc.pid, visible_only=True)
                if w.process_id() == proc.pid and w.is_visible()]

    def click(win, label):
        wait_for(lambda: next((b for b in win.descendants(control_type="Button")
                              if b.window_text() == label and b.is_enabled()), None), label).iface_invoke.Invoke()

    def status(win, marker):
        wait_for(lambda: any(marker in t.window_text() for t in win.descendants(control_type="Text")), marker)

    try:
        main = wait_for(lambda: next((w for w in windows() if "AI CutPro" in w.window_text()), None), "main window")
        status(main, "DXF:")
        click(main, "Диагностика DXF (все замечания)")
        report = wait_for(lambda: next((w for w in windows() if "Диагностика DXF" in w.window_text()), None),
                          "diagnostic report")
        status(report, "Код: GEO-3003")
        status(report, "Пересечение LINE №1 и №3: (60; 60) мм.")
        status(report, "Автоматическое исправление пока недоступно.")
        click(report, "Показать пересечение на чертеже")
        status(main, "На чертеже отмечено пересечение LINE №1 и №3. Геометрия не изменена.")
        wait_for(lambda: not any("Диагностика DXF" in w.window_text() for w in windows()), "closed report")

        def drawn_marker():
            colors = main.capture_as_image().convert("RGB").getcolors(maxcolors=2_000_000) or []
            return any(rgb == (77, 244, 165) and count >= 24 for count, rgb in colors)

        wait_for(drawn_marker, "drawn crossing marker")
        click(main, "Отменить изменение")
        status(main, "Нет изменений DXF для отмены")
        if target.read_bytes() != payload:
            raise RuntimeError("Locating a crossing changed original DXF bytes")
        print("GUI LINE crossing location PASS: exact source edges, rendered marker, no edit")
    finally:
        proc.terminate()
        try:
            proc.wait(timeout=5)
        except subprocess.TimeoutExpired:
            proc.kill()


def probe_single_line_gap(executable, branch=False, native_roundtrip=False):
    target = (pathlib.Path.cwd() / "dist" / ("line_branch.dxf" if branch else "line_gap.dxf")).resolve()
    pairs = ["0", "SECTION", "2", "HEADER", "9", "$INSUNITS", "70", "4",
             "0", "ENDSEC", "0", "SECTION", "2", "ENTITIES"]
    edges = [(10.2, 10, 190, 10), (190, 10, 190, 120), (190, 120, 10, 120), (10, 120, 10, 10)]
    if branch:
        edges.append((190, 10, 205, 20))
    for x, y, xx, yy in edges:
        pairs += ["0", "LINE", "8", "OUTER", "10", str(x), "20", str(y),
                  "11", str(xx), "21", str(yy)]
    pairs += ["0", "ENDSEC", "0", "EOF"]
    target.write_text("\n".join(pairs) + "\n", encoding="ascii")
    original = target.read_bytes()
    proc = show_tools([str(executable), "--open-dxf", str(target)],
                            cwd=executable.parent)

    def wait_for(check, label):
        for _ in range(35):
            value = check()
            if value:
                return value
            if proc.poll() is not None:
                break
            time.sleep(0.2)
        raise RuntimeError("Single LINE gap GUI: missing " + label)

    def windows():
        return [w for w in Desktop(backend="uia").windows(process=proc.pid, visible_only=True)
                if w.process_id() == proc.pid and w.is_visible()]

    def click(win, label):
        wait_for(lambda: next((b for b in win.descendants(control_type="Button")
                              if b.window_text() == label), None), label).iface_invoke.Invoke()

    def status(win, fragment):
        wait_for(lambda: any(fragment in t.window_text()
                             for t in win.descendants(control_type="Text")), fragment)

    try:
        main = wait_for(lambda: next((w for w in windows()
                                     if "AI CutPro" in w.window_text()), None), "main window")
        status(main, "DXF:")
        click(main, "Проверить один разрыв LINE")
        status(main, "Введите предел разрыва в мм")
        field = wait_for(lambda: next((e for e in main.descendants(control_type="Edit")
                                       if e.element_info.automation_id == "GapRepairLimitBox"), None),
                         "explicit maximum gap input")
        field.iface_value.SetValue("0.3")
        wait_for(lambda: field.iface_value.CurrentValue == "0.3", "maximum gap value")

        if branch:
            click(main, "Диагностика DXF (все замечания)")
            report = wait_for(lambda: next((w for w in windows()
                                          if "Диагностика DXF" in w.window_text()), None), "DXF report")
            item = wait_for(lambda: next((row for row in report.descendants(control_type="ListItem")
                                         if row.window_text().startswith("GEO-3005:")), None), "branch diagnostic")
            item.iface_selection_item.Select()
            status(report, "Слой: OUTER")
            status(report, "Это не доказывает")
            status(report, "Доступность ремонта: Автоматическое исправление недоступно")
            if any(b.window_text() == "Показать пересечение на чертеже" and b.is_enabled()
                   for b in report.descendants(control_type="Button")):
                raise RuntimeError("Branch diagnostic offered an unverified crossing marker")
            click(report, "Закрыть")
            wait_for(lambda: not any("Диагностика DXF" in w.window_text() for w in windows()), "report closed")
            click(main, "Проверить один разрыв LINE")
            status(main, "Есть развилка")
            if any("Один разрыв LINE" in w.window_text() for w in windows()):
                raise RuntimeError("Ambiguous DXF branch unexpectedly offered repair")
            click(main, "Отменить изменение")
            status(main, "Нет изменений DXF для отмены")
            if target.read_bytes() != original:
                raise RuntimeError("Refused branch repair modified the original")
            print("GUI ambiguous LINE branch PASS: GEO-3005, no repair or Undo, original unchanged")
            return

        def propose():
            click(main, "Проверить один разрыв LINE")
            dialog = wait_for(lambda: next((w for w in windows() + main.descendants(control_type="Window")
                                            if w.is_visible() and "Один разрыв LINE" in w.window_text()), None),
                              "gap confirmation")
            status(dialog, "Разрыв: 0.2 мм. Слой OUTER.")
            status(dialog, "Отрезков до: 4; после: 5.")
            status(dialog, "Проверенная площадь после: 19800 мм².")
            return dialog

        confirmation = propose()
        status(confirmation, "A и B — исходные концы")
        for _ in range(20):
            colors = confirmation.capture_as_image().convert("RGB").getcolors(maxcolors=2_000_000) or []
            counts = {rgb: count for count, rgb in colors}
            if min(counts.get((73, 220, 194), 0), counts.get((255, 202, 97), 0)) >= 60:
                break
            time.sleep(0.2)
        else:
            raise RuntimeError("Single LINE gap preview did not draw both measured source endpoints")
        print("GUI LINE gap closeup PASS: two drawn source endpoints before confirmation")
        click(confirmation, "Оставить разрыв")
        status(main, "Соединение отменено")
        click(main, "Отменить изменение")
        status(main, "Нет изменений DXF для отмены")
        click(propose(), "Это внешний контур: соединить")
        status(main, "Добавлен один соединительный LINE.")
        click(main, "Экранные контуры DXF")
        def contour_screen():
            return next((w for w in windows() + main.descendants(control_type="Window")
                         if w.is_visible() and "Экранные контуры DXF" in w.window_text()), None)
        screen = wait_for(contour_screen, "repaired contour screen")
        status(screen, "Материальные контуры: 1; вырезы: 0.")
        click(screen, "Закрыть контуры")
        wait_for(lambda: contour_screen() is None, "screen closed")
        click(main, "Отменить изменение")
        status(main, "Изменение отменено")
        click(main, "Экранные контуры DXF")
        status(main, "Экранные контуры DXF недоступны:")
        if contour_screen() is not None:
            raise RuntimeError("Contour screen reused the valid edited geometry after Undo")
        print("GUI DXF contour screen Undo PASS: prior edited snapshot not reused")
        click(main, "Повторить изменение")
        status(main, "Изменение повторено")
        click(main, "Проверить один разрыв LINE")
        status(main, "Нужны ровно два свободных конца")
        if target.read_bytes() != original:
            raise RuntimeError("Single LINE gap repair modified the original")
        print("GUI single LINE gap repair PASS: explicit intent, measured gap, cancel/apply/Undo/Redo")
        if native_roundtrip:
            import ezdxf
            from windows_dxf_picker import choose_dxf

            output = target.with_name("line-gap-repaired.dxf")
            output.unlink(missing_ok=True)

            def owned_windows():
                roots = windows()
                return roots + [w for root in roots for w in root.descendants(control_type="Window")
                                if w.process_id() == proc.pid and w.is_visible()]

            click(main, "Сохранить проверенные контуры DXF")
            choose_dxf(owned_windows, wait_for, "Сохранить аналитические DXF-контуры", output)
            status(main, "DXF сохранён: 1 контур(ов), площадь")
            status(main, "Файл: " + output.name + ".")
            readback = ezdxf.readfile(output)
            model = tuple(readback.modelspace())
            if readback.dxfversion != "AC1032" or readback.units != 4 or len(model) != 5:
                raise RuntimeError("The repaired file is not a five-LINE millimetre R2018 drawing")
            if any(e.dxftype() != "LINE" for e in model):
                raise RuntimeError("Repair unexpectedly introduced other entity types")
            expected = {tuple(sorted(((x, y, 0), (xx, yy, 0))))
                        for x, y, xx, yy in edges + [(10, 10, 10.2, 10)]}
            actual = {tuple(sorted((tuple(e.dxf.start), tuple(e.dxf.end)))) for e in model}
            if actual != expected:
                raise RuntimeError("Repair lost, moved, or substituted a source segment")
            click(main, "Открыть DXF (предпросмотр)")
            choose_dxf(owned_windows, wait_for, "Открыть DXF для просмотра", output)
            status(main, "Аналитическая вложенность: 1 контур(ов), площадь с учётом внутренних контуров 19800 мм².")
            click(main, "Отменить изменение")
            status(main, "Нет изменений DXF для отмены")
            if target.read_bytes() != original:
                raise RuntimeError("Native Save or Open modified the damaged source")
            print("GUI native line-gap repair PASS: five exact edges, new DXF, reopen and unchanged source")
    finally:
        proc.terminate()
        try:
            proc.wait(timeout=5)
        except subprocess.TimeoutExpired:
            proc.kill()


def probe_selected_dxf_line(executable):
    """Real DXF LINE from a specific layer becomes the preview input."""
    path = pathlib.Path.cwd() / "dist" / "gui_line_operation.dxf"
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(
        "0\nSECTION\n2\nHEADER\n9\n$INSUNITS\n70\n4\n0\nENDSEC\n"
        "0\nSECTION\n2\nENTITIES\n0\nLINE\n8\nCUT_SAMPLE\n"
        "10\n15\n20\n35\n11\n180\n21\n35\n"
        "0\nLINE\n8\nCUT_SAMPLE\n10\n180\n20\n35\n11\n180\n21\n75\n"
        "0\nARC\n8\nCURVES\n10\n60\n20\n50\n40\n20\n50\n0\n51\n90\n"
        "0\nLINE\n8\nCURVES\n10\n80\n20\n50\n11\n110\n21\n50\n"
        "0\nLWPOLYLINE\n8\nCURVES\n90\n2\n70\n0\n"
        "10\n20\n20\n20\n42\n1\n10\n60\n20\n20\n"
        "0\nENDSEC\n0\nEOF\n",
        encoding="ascii")
    launched = show_tools([str(executable), "--open-dxf", str(path)],
                                cwd=executable.parent)
    try:
        app = None
        for _ in range(40):
            if launched.poll() is not None:
                raise RuntimeError("AI CutPro exited before LINE preview")
            matches = [w for w in Desktop(backend="uia").windows()
                       if w.process_id() == launched.pid
                       and "AI CutPro" in w.window_text()]
            if matches:
                app = matches[0]
                break
            time.sleep(0.25)
        if app is None:
            raise RuntimeError("DXF LINE preview app was not found")
        buttons = [b for b in app.descendants(control_type="Button")
                   if b.window_text() == "Технологические линии (предпросмотр)"]
        if len(buttons) != 1:
            raise RuntimeError("DXF LINE preview button missing")
        buttons[0].iface_invoke.Invoke()
        operation_window = None
        for _ in range(30):
            found = [w for w in Desktop(backend="uia").windows()
                     if w.process_id() == launched.pid
                     and "Технологические линии" in w.window_text()]
            if found:
                operation_window = found[0]
                break
            time.sleep(0.25)
        if operation_window is None:
            raise RuntimeError("DXF LINE operation editor did not open")
        entries = [x.window_text() for x in
                   operation_window.descendants(control_type="Text")]
        if not any("CUT_SAMPLE" in item and "15" in item and "180" in item
                   for item in entries):
            # A ComboBox's items may not appear as Text until the list is open.
            combo = operation_window.descendants(control_type="ComboBox")
            if not combo:
                raise RuntimeError("DXF LINE selector absent")
            combo[0].expand()
            entries = [x.window_text() for x in
                       operation_window.descendants(control_type="ListItem")]
            if not any("CUT_SAMPLE" in item for item in entries):
                raise RuntimeError("Imported DXF LINE not offered in selector")
            combo[0].collapse()
        select_first = [button for button in operation_window.descendants(control_type="Button")
                        if button.window_text() == "Применить выбранную DXF LINE"]
        if len(select_first) != 1:
            raise RuntimeError("DXF LINE explicit selection button missing")
        select_first[0].iface_invoke.Invoke()
        for _ in range(15):
            details = [item.window_text() for item in
                       operation_window.descendants(control_type="Text")]
            if any("Источник DXF LINE №1" in value and "CUT_SAMPLE" in value
                   and "X 15" in value and "X 180" in value
                   for value in details):
                break
            time.sleep(0.2)
        else:
            raise RuntimeError(
                "DXF LINE selection did not report imported endpoints: " +
                repr(details))
        # Verify the actual editor inputs, not just a success message.
        # Edit controls are ordered by the four coordinate fields, followed
        # by the inset/cut/skip parameters in SheetOperationsWindow.
        edits = operation_window.descendants(control_type="Edit")
        if len(edits) < 8:
            raise RuntimeError(
                f"Expected eight numeric editor fields, found {len(edits)}")
        coordinate_values = []
        for field in edits[:4]:
            try:
                raw_value = field.iface_value.CurrentValue
            except Exception as exc:
                raise RuntimeError(
                    "Numeric coordinate field has no readable UIA value") from exc
            coordinate_values.append(raw_value)
        try:
            actual = tuple(float(value.replace(",", ".")) for value in coordinate_values)
        except ValueError as exc:
            raise RuntimeError(
                "Selected DXF coordinates not numeric: " + repr(coordinate_values)) from exc
        if actual != (15.0, 35.0, 180.0, 35.0):
            raise RuntimeError(
                "DXF selection did not populate coordinate text boxes: "
                + repr(coordinate_values))
        preset_buttons = [b for b in operation_window.descendants(control_type="Button")
                          if b.window_text() == "Применить шаблон к выбранной линии"]
        if len(preset_buttons) != 1:
            raise RuntimeError("DXF LINE preset action not found")
        preset_buttons[0].iface_invoke.Invoke()
        for _ in range(15):
            labels = [x.window_text() for x in
                      operation_window.descendants(control_type="Text")]
            if any("Шаблон подготовлен" in value for value in labels):
                break
            time.sleep(0.2)
        else:
            raise RuntimeError("Open-cut preset did not update the editor preview")
        chain_buttons = [b for b in operation_window.descendants(control_type="Button")
                         if b.window_text() == "Предпросмотр связанной цепочки DXF LINE"]
        if len(chain_buttons) != 1:
            raise RuntimeError("Open DXF LINE chain preview button missing")
        chain_buttons[0].iface_invoke.Invoke()
        for _ in range(15):
            labels = [x.window_text() for x in
                      operation_window.descendants(control_type="Text")]
            if any("Предпросмотр цепочки: 2 DXF LINE" in value for value in labels):
                break
            time.sleep(0.2)
        else:
            raise RuntimeError("Connected DXF LINE chain did not preview in GUI")
        chain_assign = [b for b in operation_window.descendants(control_type="Button")
                        if b.window_text() == "Назначить открытую цепочку (группа)"]
        chain_clear = [b for b in operation_window.descendants(control_type="Button")
                       if b.window_text() == "Снять назначение цепочки"]
        if len(chain_assign) != 1 or len(chain_clear) != 1:
            raise RuntimeError("Chain assignment or removal action missing")
        chain_assign[0].iface_invoke.Invoke()
        for _ in range(15):
            labels = [x.window_text() for x in
                      operation_window.descendants(control_type="Text")]
            if any("Сохранено цепочек: 1" in value for value in labels):
                break
            time.sleep(0.2)
        else:
            raise RuntimeError("Connected DXF chain was not assigned")
        chain_clear[0].iface_invoke.Invoke()
        for _ in range(15):
            labels = [x.window_text() for x in
                      operation_window.descendants(control_type="Text")]
            if any("Осталось цепочек: 0" in value for value in labels):
                break
            time.sleep(0.2)
        else:
            raise RuntimeError("Connected DXF chain was not removed")
        assign_buttons = [b for b in operation_window.descendants(control_type="Button")
                          if b.window_text() == "Назначить операцию выбранной DXF LINE (сеанс)"]
        if len(assign_buttons) != 1:
            raise RuntimeError("Session operation assignment action not found")
        assign_buttons[0].iface_invoke.Invoke()
        for _ in range(15):
            labels = [x.window_text() for x in
                      operation_window.descendants(control_type="Text")]
            if any("Назначено линий: 1" in value for value in labels):
                break
            time.sleep(0.2)
        else:
            raise RuntimeError("Imported DXF LINE operation was not assigned")
        clear_buttons = [b for b in operation_window.descendants(control_type="Button")
                         if b.window_text() == "Снять назначение с DXF LINE"]
        if len(clear_buttons) != 1:
            raise RuntimeError("Session operation clear action not found")
        clear_buttons[0].iface_invoke.Invoke()
        for _ in range(15):
            labels = [x.window_text() for x in
                      operation_window.descendants(control_type="Text")]
            if any("Назначено линий: 0" in value for value in labels):
                break
            time.sleep(0.2)
        else:
            raise RuntimeError("Imported DXF LINE operation was not cleared")
        review_buttons = [b for b in operation_window.descendants(control_type="Button")
                          if b.window_text() == "Проверить назначения открытых DXF LINE"]
        if len(review_buttons) != 1:
            raise RuntimeError("GEO-3001 intent review action missing")
        review_buttons[0].iface_invoke.Invoke()
        for _ in range(15):
            labels = [x.window_text() for x in operation_window.descendants(control_type="Text")]
            if any("Проверка GEO-3001" in value and "не назначено: 3" in value
                   for value in labels):
                break
            time.sleep(0.2)
        else:
            raise RuntimeError("GEO-3001 did not report unresolved imported LINE")
        curve_buttons = [b for b in operation_window.descendants(control_type="Button")
                         if b.window_text() == "Предпросмотр открытой DXF-дуги/полилинии"]
        if len(curve_buttons) != 1:
            raise RuntimeError("ARC/POLYLINE independent preview action missing")
        pick_curve = [b for b in operation_window.descendants(control_type="Button")
                      if b.window_text() == "Выбрать первую импортированную DXF-кривую"]
        if len(pick_curve) != 1:
            raise RuntimeError("Explicit imported curve selection button missing")
        pick_curve[0].iface_invoke.Invoke()
        for _ in range(15):
            labels = [x.window_text() for x in
                      operation_window.descendants(control_type="Text")]
            if any("Предпросмотр кривой: DxfArc" in value and
                   "аналитическая длина" in value for value in labels):
                break
            time.sleep(0.2)
        else:
            raise RuntimeError(
                "Imported ARC was not rendered in DXF curve preview; "
                + "labels=" + repr(labels)
                + "; buttons=" + repr([b.window_text() for b in curve_buttons]))
        mixed_buttons = [b for b in operation_window.descendants(control_type="Button")
                         if b.window_text() ==
                         "Предпросмотр смешанной цепочки LINE/ARC/POLYLINE"]
        if len(mixed_buttons) != 1:
            raise RuntimeError("Mixed LINE/ARC preview action missing")
        mixed_buttons[0].iface_invoke.Invoke()
        for _ in range(15):
            labels = [x.window_text() for x in
                      operation_window.descendants(control_type="Text")]
            if any("Смешанная цепочка: 2 DXF-объектов" in value
                   and "Аналитические дуги сохранены" in value for value in labels):
                break
            time.sleep(0.2)
        else:
            raise RuntimeError("Connected imported ARC+LINE was not previewed: " + repr(labels))
        mixed_assign = [b for b in operation_window.descendants(control_type="Button")
                        if b.window_text() ==
                        "Назначить смешанную цепочку (предпросмотр)"]
        mixed_remove = [b for b in operation_window.descendants(control_type="Button")
                        if b.window_text() ==
                        "Снять назначение смешанной цепочки"]
        mixed_save = [b for b in operation_window.descendants(control_type="Button")
                      if b.window_text() ==
                      "Сохранить смешанные назначения (.json)"]
        mixed_load = [b for b in operation_window.descendants(control_type="Button")
                      if b.window_text() ==
                      "Загрузить смешанные назначения (.json)"]
        if not (len(mixed_assign) == len(mixed_remove) ==
                len(mixed_save) == len(mixed_load) == 1):
            raise RuntimeError("Mixed annotation assignment and JSON actions missing")
        mixed_assign[0].iface_invoke.Invoke()
        for _ in range(15):
            labels = [x.window_text() for x in
                      operation_window.descendants(control_type="Text")]
            if any("Назначена смешанная цепочка. Всего: 1" in value
                   for value in labels):
                break
            time.sleep(0.2)
        else:
            raise RuntimeError("Imported ARC/LINE mixed assignment failed: " + repr(labels))
        mixed_remove[0].iface_invoke.Invoke()
        for _ in range(15):
            labels = [x.window_text() for x in
                      operation_window.descendants(control_type="Text")]
            if any("Смешанных цепочек осталось: 0" in value
                   for value in labels):
                break
            time.sleep(0.2)
        else:
            raise RuntimeError("Mixed annotation removal failed: " + repr(labels))
        operation_window.close()
        print("GUI mixed ARC+LINE preview and assignment/removal PASS")
    finally:
        launched.terminate()
        try:
            launched.wait(timeout=5)
        except subprocess.TimeoutExpired:
            launched.kill()



def probe_project_file(executable):
    """Reopen an actual v1 JSON project through the same model as the UI."""
    import json
    fixture = pathlib.Path.cwd() / "dist" / "gui_project_fixture.json"
    fixture.parent.mkdir(parents=True, exist_ok=True)
    fixture.write_text(json.dumps({
        "FormatVersion": 1, "Name": "GUI_PROJECT_ROUNDTRIP",
        "Sheet": {"WidthMm": 800, "HeightMm": 500},
        "Parts": [{"Name": "GUI_BRACKET", "WidthMm": 80,
                   "HeightMm": 50, "Quantity": 3}],
        "Material": "Steel", "ThicknessMm": 2.5
    }), encoding="utf-8")
    proc = show_tools([str(executable), "--open-project", str(fixture)],
                            cwd=executable.parent)
    try:
        project_window = None
        for _ in range(30):
            if proc.poll() is not None:
                raise RuntimeError("Project fixture process exited early")
            matches = [w for w in Desktop(backend="uia").windows()
                       if w.process_id() == proc.pid and
                       "AI CutPro" in w.window_text()]
            if matches:
                project_window = matches[0]
                break
            time.sleep(0.25)
        if project_window is None:
            raise RuntimeError("Reopened project window did not appear")
        for _ in range(20):
            labels = [x.window_text() for x in
                      project_window.descendants(control_type="Text")]
            if any("GUI_PROJECT_ROUNDTRIP" in t and
                   "800" in t and "500" in t for t in labels):
                break
            time.sleep(0.3)
        else:
            raise RuntimeError("Real project JSON did not reopen in GUI: " +
                               repr(labels[-10:]))
        print("GUI project file PASS: parsed real JSON and reopened dimensions")
    finally:
        proc.terminate()
        try:
            proc.wait(timeout=5)
        except subprocess.TimeoutExpired:
            proc.kill()


def probe_embedded_project_file(executable, native_roundtrip=False):
    """Real project JSON with native DXF and technology is reopened by Avalonia."""
    fixture = pathlib.Path.cwd() / "external-dxf-fixtures" / "embedded_gui_project.json"
    if not fixture.is_file():
        raise RuntimeError("Verified core project/embedded-DXF fixture was not generated")
    fixture_bytes = fixture.read_bytes()
    proc = show_tools([str(executable), "--open-project", str(fixture)],
                            cwd=executable.parent)
    try:
        window = None
        for _ in range(30):
            if proc.poll() is not None:
                raise RuntimeError("Embedded DXF project process exited before UI")
            matches = [w for w in Desktop(backend="uia").windows()
                       if w.process_id() == proc.pid and
                       "AI CutPro" in w.window_text()]
            if matches:
                window = matches[0]
                break
            time.sleep(0.25)
        if window is None:
            raise RuntimeError("Embedded project window did not appear")
        for _ in range(20):
            labels = [w.window_text() for w in
                      window.descendants(control_type="Text")]
            if any("DXF technology project" in t and
                   "200" in t and "130" in t for t in labels):
                break
            time.sleep(0.3)
        else:
            raise RuntimeError("Embedded DXF project was not reopened: " + repr(labels[-12:]))
        replacement_actions = [b for b in window.descendants(control_type="Button")
                               if b.window_text() ==
                               "Заменить DXF проекта (сброс назначений)"]
        if len(replacement_actions) != 1 or not replacement_actions[0].is_visible():
            raise RuntimeError(
                "Embedded DXF source replacement must be visibly available "
                "with an explicit reset-assignments label")
        print("GUI DXF replacement entry PASS: explicit reset action visible")
        buttons = [b for b in window.descendants(control_type="Button")
                   if b.window_text() == "Технологические линии (предпросмотр)"]
        if len(buttons) != 1:
            raise RuntimeError("Embedded DXF editor button missing")
        buttons[0].iface_invoke.Invoke()
        editor = None
        for _ in range(20):
            matches = [w for w in Desktop(backend="uia").windows()
                       if w.process_id() == proc.pid and
                       "Технологические линии" in w.window_text()]
            if matches:
                editor = matches[0]
                break
            time.sleep(0.25)
        if editor is None:
            raise RuntimeError("Embedded DXF technology editor did not reopen")
        labels = [w.window_text() for w in editor.descendants(control_type="Text")]
        if not any("смешанных 1" in value and "Из проекта восстановлено" in value
                   for value in labels):
            raise RuntimeError("Saved ARC technology was not restored: " + repr(labels))
        editor.close()
        for _ in range(30):
            main_labels = [t.window_text() for t in
                           window.descendants(control_type="Text")]
            if any("Назначения DXF сохранены в текущем проекте" in t
                   for t in main_labels):
                break
            time.sleep(0.2)
        else:
            raise RuntimeError("Technology editor did not finish closing: " +
                               repr(main_labels[-12:]))
        print("GUI embedded DXF project PASS: original geometry and ARC annotation restored")
        new_buttons = [b for b in window.descendants(control_type="Button")
                       if b.window_text() == "Создать новый проект"]
        if len(new_buttons) != 1:
            raise RuntimeError("New project action absent in embedded DXF session")
        new_buttons[0].iface_invoke.Invoke()
        cancel = None
        for _ in range(30):
            choices = [b for b in window.descendants(control_type="Button")
                       if b.window_text() == "Отменить смену проекта"
                       and b.is_visible()]
            if choices:
                cancel = choices[0]
                break
            time.sleep(0.2)
        if cancel is None:
            labels = [t.window_text() for t in window.descendants(control_type="Text")]
            raise RuntimeError("Inline project replacement confirmation missing: " +
                               repr(labels[-14:]))
        cancel.iface_invoke.Invoke()
        for _ in range(20):
            labels = [t.window_text() for t in window.descendants(control_type="Text")]
            if any("Смена проекта отменена" in t for t in labels):
                break
            time.sleep(0.2)
        else:
            raise RuntimeError("Project cancellation was not acknowledged")
        # The DXF preview remains active after cancel; use its own details,
        # not incidental Edit control text that UIA backends may omit.
        after_cancel = [t.window_text() for t in window.descendants(control_type="Text")]
        if not any("DXF: щёлкните по прямой LINE" in t for t in after_cancel):
            raise RuntimeError("Cancelling replacement unexpectedly removed DXF geometry")
        print("GUI project safety PASS: cancel preserves embedded DXF state")
        # Use the real native DXF picker with a distinct closed circle.
        # The original open ARC chain is restored by Undo, not by reopening.
        replacement = (pathlib.Path.cwd() / "dist" / "a1_replacement.dxf").resolve()
        replacement.write_text(
            "0\nSECTION\n2\nHEADER\n9\n$INSUNITS\n70\n4\n0\nENDSEC\n"
            "0\nSECTION\n2\nENTITIES\n0\nCIRCLE\n8\nREPLACEMENT\n"
            "10\n100\n20\n65\n40\n10\n0\nENDSEC\n0\nEOF\n",
            encoding="ascii")
        def wait_for(find, description):
            for _ in range(75):
                found = find()
                if found:
                    return found
                time.sleep(0.2)
            raise RuntimeError("DXF replacement: " + description)
        def named(owner, label):
            return next((b for b in owner.descendants(control_type="Button")
                         if b.window_text() == label and b.is_visible()), None)
        def owned(title):
            candidates = Desktop(backend="uia").windows()
            candidates += window.descendants(control_type="Window")
            return next((w for w in candidates if w.process_id() == proc.pid
                         and w.window_text() == title and w.is_visible()), None)
        def status(fragment):
            wait_for(lambda: any(fragment in t.window_text() for t in
                                 window.descendants(control_type="Text")), fragment)
        def choose_replacement(cancel_picker=False):
            wait_for(lambda: named(window, "Заменить DXF проекта (сброс назначений)"),
                     "replacement action").iface_invoke.Invoke()
            picker = wait_for(lambda: owned("Выбрать новый исходный DXF проекта (миллиметры)"),
                              "native picker")
            field = next((e for e in picker.descendants(control_type="Edit")
                          if e.element_info.automation_id in ("1148", "1001")
                          and e.is_visible() and e.is_enabled()), None)
            if field is None:
                raise RuntimeError("DXF picker filename control missing")
            field.set_focus()
            field.type_keys("^a", set_foreground=True)
            field.type_keys(str(replacement), with_spaces=True, pause=0.01,
                            set_foreground=True)
            if field.iface_value.CurrentValue != str(replacement):
                raise RuntimeError("DXF picker filename mismatch")
            field.type_keys("{ESC}" if cancel_picker else "{ENTER}", set_foreground=True)
            wait_for(lambda: not owned("Выбрать новый исходный DXF проекта (миллиметры)"),
                     "native picker did not close")
            if not cancel_picker:
                return wait_for(lambda: owned("AI CutPro | Замена DXF и сброс назначений"),
                                "reset confirmation")
        choose_replacement(cancel_picker=True)
        status("Круговых элементов нет.")
        modal = choose_replacement()
        wait_for(lambda: named(modal, "Отменить замену"), "cancel reset").iface_invoke.Invoke()
        status("Замена отменена. Исходный DXF и назначения не изменены.")
        status("Круговых элементов нет.")
        modal = choose_replacement()
        wait_for(lambda: named(modal, "Заменить DXF и сбросить ВСЕ назначения"),
                 "confirm reset").iface_invoke.Invoke()
        status("DXF заменён, все прежние назначения сброшены.")
        status("Ø 20 мм: 1 шт.")
        wait_for(lambda: named(window, "Отменить изменение"), "Undo").iface_invoke.Invoke()
        status("Изменение отменено")
        status("Круговых элементов нет.")
        wait_for(lambda: named(window, "Технологические линии (предпросмотр)"),
                 "technology editor").iface_invoke.Invoke()
        restored_editor = wait_for(lambda: owned("AI CutPro | Технологические линии")
            or next((w for w in Desktop(backend="uia").windows()
                     if w.process_id() == proc.pid and
                     "Технологические линии" in w.window_text()), None), "restored editor")
        wait_for(lambda: any("смешанных 1" in t.window_text() for t in
                             restored_editor.descendants(control_type="Text")),
                 "original mixed annotation restored by Undo")
        restored_editor.close()
        status("Назначения DXF сохранены в текущем проекте")
        print("GUI native DXF replacement PASS: picker cancel, reset cancel, confirm, geometry and annotation Undo")

        if native_roundtrip:
            import json
            from windows_dxf_picker import choose_dxf

            target = (pathlib.Path.cwd() / "dist" / "b2-mixed-after-undo.json").resolve()
            target.unlink(missing_ok=True)

            def project_windows():
                roots = [w for w in Desktop(backend="uia").windows(process=proc.pid, visible_only=True)
                         if w.process_id() == proc.pid and w.is_visible()]
                return roots + [w for w in window.descendants(control_type="Window")
                                if w.process_id() == proc.pid and w.is_visible()]

            def use_project_picker(save, cancel=False, path=target, expect_confirmation=False):
                action = "Сохранить" if save else "Открыть"
                wait_for(lambda: named(window, action + " проект (.json)"), action).iface_invoke.Invoke()
                if expect_confirmation:
                    confirm = wait_for(lambda: owned("AI CutPro | Подтверждение смены проекта"),
                                       "active DXF project change confirmation")
                    wait_for(lambda: named(confirm, "Продолжить без сохранения"),
                             "continue without saving").iface_invoke.Invoke()
                choose_dxf(project_windows, wait_for, action + " рабочий проект AI CutPro",
                           path, "{ESC}" if cancel else "{ENTER}")

            wait_for(lambda: named(window, "Технологические линии (предпросмотр)"),
                     "open editor for explicit mixed interval assignment").iface_invoke.Invoke()
            assignment_editor = wait_for(lambda: next((w for w in project_windows()
                if "Технологические линии" in w.window_text()), None), "assignment editor")
            wait_for(lambda: named(assignment_editor, "Выбрать первую импортированную DXF-кривую"),
                     "select ARC").iface_invoke.Invoke()
            wait_for(lambda: named(assignment_editor, "Снять назначение смешанной цепочки"),
                     "remove previous annotation").iface_invoke.Invoke()
            wait_for(lambda: any("Смешанных цепочек осталось: 0" in t.window_text()
                                 for t in assignment_editor.descendants(control_type="Text")),
                     "existing stripe removed")
            wait_for(lambda: named(assignment_editor, "Настроить экранные интервалы смешанной цепочки"),
                     "open stripe ruler").iface_invoke.Invoke()
            stripe = wait_for(lambda: next((w for w in project_windows() +
                assignment_editor.descendants(control_type="Window")
                if w.window_text() == "AI CutPro | Экранные интервалы DXF" and w.is_visible()), None), "native stripe controls")
            def stripe_edit(automation_id, value):
                box = wait_for(lambda: next((e for e in stripe.descendants(control_type="Edit")
                    if e.element_info.automation_id == automation_id), None), automation_id)
                box.iface_value.SetValue(value)
                wait_for(lambda: box.iface_value.CurrentValue == value, automation_id + " updated")

            stripe_edit("DxfStripeMarkMm", "0")
            wait_for(lambda: any("Настройка отклонена:" in t.window_text()
                                 for t in stripe.descendants(control_type="Text")), "invalid zero length")
            if wait_for(lambda: named(stripe, "Применить экранную аннотацию"),
                        "disabled apply control").is_enabled():
                raise RuntimeError("Zero-mark pattern incorrectly enabled user acceptance")
            stripe_edit("DxfStripeMarkMm", "17")
            stripe_edit("DxfStripeBlankMm", "11")
            checkbox = wait_for(lambda: next((c for c in stripe.descendants(control_type="CheckBox")
                if c.element_info.automation_id == "DxfStripeBeginBlank"), None), "blank-first phase")
            checkbox.iface_toggle.Toggle()
            wait_for(lambda: any("Экранные интервалы: 9." in t.window_text() and "Сначала пауза." in t.window_text()
                                 for t in stripe.descendants(control_type="Text")), "nine displayed intervals")
            def both_stripe_colors():
                colors = stripe.capture_as_image().convert("RGB").getcolors(maxcolors=2_000_000) or []
                counts = {rgb: count for count, rgb in colors}
                return min(counts.get((50, 203, 172), 0), counts.get((180, 187, 199), 0)) >= 60
            wait_for(both_stripe_colors, "both visible colors on the ruler")
            wait_for(lambda: named(stripe, "Применить экранную аннотацию"), "apply valid intervals").iface_invoke.Invoke()
            wait_for(lambda: any("Назначена смешанная цепочка. Всего: 1." in t.window_text() and
                                 "Экранные интервалы: 9" in t.window_text()
                                 for t in assignment_editor.descendants(control_type="Text")), "explicit assignment")
            assignment_editor.close()
            status("Назначения DXF сохранены в текущем проекте")
            print("GUI mixed DXF stripe ruler PASS: invalid lengths blocked, two colors, explicit assignment")

            use_project_picker(save=True, cancel=True)
            if target.exists():
                raise RuntimeError("Cancel produced an embedded project file")
            use_project_picker(save=True)
            status("Проект, исходный DXF и назначения сохранены в одном JSON. Команд станку нет.")
            if not target.is_file():
                raise RuntimeError("Native Save produced no bundle at the requested path")
            frozen_snapshot = target.read_bytes()
            baseline = json.loads(fixture_bytes)
            actual = json.loads(frozen_snapshot)
            expected_bundle = baseline["DxfWorkspace"]
            actual_bundle = actual["DxfWorkspace"]
            if (actual["Name"] != baseline["Name"] or actual["Sheet"] != baseline["Sheet"]
                    or actual_bundle["SourceAsciiDxf"] != expected_bundle["SourceAsciiDxf"]
                    or json.loads(actual_bundle["MixedAnnotationsJson"]) !=
                       json.loads(expected_bundle["MixedAnnotationsJson"])
                    or json.loads(actual_bundle["LineAnnotationsJson"]) !=
                       json.loads(expected_bundle["LineAnnotationsJson"])):
                raise RuntimeError("Native Save modified source geometry or restored DXF assignment payload")
            stored = json.loads(actual_bundle["MixedAnnotationsJson"])
            if (stored.get("Version") != 2 or len(stored["Entries"]) != 1
                    or stored["Entries"][0]["SelectedShapeIndex"] != 1
                    or stored["Entries"][0].get("DisplayPattern") != {
                        "MarkMm": 17, "BlankMm": 11, "BeginWithBlank": True}):
                raise RuntimeError("Native Save lost the selected ARC or the mixed display stripe data")
            # Switch to a project without DXF to prove the reopened annotation
            # comes from disk, rather than a still-live Undo snapshot.
            wait_for(lambda: named(window, "Создать новый проект"), "new project").iface_invoke.Invoke()
            wait_for(lambda: named(window, "Подтвердить новый проект без сохранения"),
                     "confirm new project").iface_invoke.Invoke()
            status("Создан новый редактируемый проект.")
            wait_for(lambda: not any("DXF: щёлкните по прямой LINE" in t.window_text()
                                     for t in window.descendants(control_type="Text")),
                     "DXF cleared by new project")
            use_project_picker(save=False)
            status("Проект «DXF technology project» открыт:")
            status("Круговых элементов нет.")
            wait_for(lambda: named(window, "Технологические линии (предпросмотр)"),
                     "reopened project editor").iface_invoke.Invoke()
            reopened_editor = wait_for(lambda: next((w for w in project_windows()
                if "Технологические линии" in w.window_text()), None), "reopened embedded DXF editor")
            wait_for(lambda: any("смешанных 1" in t.window_text() and "Из проекта восстановлено" in t.window_text()
                                 for t in reopened_editor.descendants(control_type="Text")),
                     "saved mixed ARC assignment restored from disk")
            def show_saved_pattern(editor):
                wait_for(lambda: named(editor, "Выбрать первую импортированную DXF-кривую"),
                         "select the saved ARC").iface_invoke.Invoke()
                wait_for(lambda: named(editor, "Предпросмотр смешанной цепочки LINE/ARC/POLYLINE"),
                         "preview the analytic chain").iface_invoke.Invoke()
                wait_for(lambda: any("Смешанная цепочка: 3 DXF-объектов" in t.window_text() and
                                     "Экранные интервалы: 9; метка 17 мм; пауза 11 мм; сначала пауза." in t.window_text()
                                     for t in editor.descendants(control_type="Text")),
                         "restored screen intervals and three source entities")

            show_saved_pattern(reopened_editor)
            reopened_editor.close()
            status("Назначения DXF сохранены в текущем проекте")
            if target.read_bytes() != frozen_snapshot or fixture.read_bytes() != fixture_bytes:
                raise RuntimeError("The original fixture or saved snapshot was modified")
            print("GUI native embedded DXF project Save/Open PASS: exact mixed ARC assignment after Undo")

            conflict_path = fixture.with_name("embedded_gui_conflict.json").resolve(strict=True)
            conflict_bytes = conflict_path.read_bytes()
            use_project_picker(save=False, path=conflict_path, expect_confirmation=True)
            status("Открытие проекта отклонено: Embedded DXF annotations conflict:")
            status("Круговых элементов нет.")
            if any("CONFLICT_MUST_NOT_BE_ADOPTED" in t.window_text()
                   for t in window.descendants(control_type="Text")):
                raise RuntimeError("Rejected project unexpectedly replaced the active project")
            wait_for(lambda: named(window, "Технологические линии (предпросмотр)"),
                     "active editor after failed Open").iface_invoke.Invoke()
            active_editor = wait_for(lambda: next((w for w in project_windows()
                if "Технологические линии" in w.window_text()), None), "existing technology editor")
            wait_for(lambda: any("смешанных 1" in t.window_text() and "Из проекта восстановлено" in t.window_text()
                                 for t in active_editor.descendants(control_type="Text")),
                     "existing mixed assignment remains after failed Open")
            show_saved_pattern(active_editor)
            active_editor.close()
            status("Назначения DXF сохранены в текущем проекте")
            if (fixture.read_bytes() != fixture_bytes or target.read_bytes() != frozen_snapshot
                    or conflict_path.read_bytes() != conflict_bytes):
                raise RuntimeError("Failure to open a conflicting project changed a project file")
            print("GUI native mixed DXF intervals PASS: exact JSON, reopened striping and retained after conflict")
            print("GUI native DXF assignment conflict PASS: rejected, active ARC and all files unchanged")


    finally:
        proc.terminate()
        try:
            proc.wait(timeout=5)
        except subprocess.TimeoutExpired:
            proc.kill()


def probe_embedded_direct_edit(executable):
    """Exercise cancellation, actual geometry edit and joint history in hosted UI."""
    fixture = pathlib.Path.cwd() / "external-dxf-fixtures" / "embedded_gui_edit.json"
    if not fixture.is_file():
        raise RuntimeError("Closed embedded edit fixture absent")
    proc = show_tools([str(executable), "--open-project", str(fixture)],
                            cwd=executable.parent)
    def wait_for(find, description):
        for _ in range(40):
            value = find()
            if value:
                return value
            time.sleep(0.2)
        raise RuntimeError("Embedded edit GUI: " + description)
    def button(window, label):
        return next((b for b in window.descendants(control_type="Button")
                     if b.window_text() == label), None)
    def status(window, fragment):
        return wait_for(lambda: any(fragment in t.window_text()
                        for t in window.descendants(control_type="Text")), fragment)
    try:
        window = wait_for(lambda: next((w for w in Desktop(backend="uia").windows()
                          if w.process_id() == proc.pid and
                          "AI CutPro" in w.window_text()), None), "main window")
        def expect_line_annotations(count):
            def find_editor():
                candidates = Desktop(backend="uia").windows()
                candidates += window.descendants(control_type="Window")
                return next((w for w in candidates if w.process_id() == proc.pid
                             and "Технологические линии" in w.window_text()
                             and w.is_visible()), None)
            label = "Технологические линии (предпросмотр)"
            wait_for(lambda: button(window, label), label).iface_invoke.Invoke()
            editor = wait_for(find_editor, "technology editor")
            try:
                status(editor, f"Из проекта восстановлено: LINE {count},")
            finally:
                editor.close()
            wait_for(lambda: not find_editor(), "technology editor did not close")
            status(window, "Назначения DXF сохранены в текущем проекте")

        expect_line_annotations(1)
        label = "Добавить круглое отверстие (предпросмотр)"
        def edit_dialog():
            wait_for(lambda: button(window, label), label).iface_invoke.Invoke()
            def find_confirmation():
                # Owned Avalonia dialogs may be exposed as child windows, not
                # top-level desktop windows on hosted Windows UIA.
                candidates = [w for w in Desktop(backend="uia").windows()
                              if w.process_id() == proc.pid]
                candidates += window.descendants(control_type="Window")
                for candidate in candidates:
                    if button(candidate, "Применить и сбросить назначения"):
                        return candidate
                return None
            try:
                return wait_for(find_confirmation, "edit confirmation")
            except RuntimeError as exc:
                labels = [t.window_text() for t in window.descendants(control_type="Text")]
                titles = [w.window_text() for w in Desktop(backend="uia").windows()
                          if w.process_id() == proc.pid]
                raise RuntimeError("Edit confirmation absent; application status="
                                   + repr(labels[-30:]) + "; windows=" + repr(titles)) from exc
        dialog = edit_dialog()
        wait_for(lambda: button(dialog, "Отмена"), "cancel").iface_invoke.Invoke()
        status(window, "Правка отменена")
        status(window, "Круговых элементов нет.")
        wait_for(lambda: button(window, "Отменить изменение"), "undo").iface_invoke.Invoke()
        status(window, "Нет изменений DXF для отмены")
        expect_line_annotations(1)
        dialog = edit_dialog()
        wait_for(lambda: button(dialog, "Применить и сбросить назначения"),
                 "confirm").iface_invoke.Invoke()
        status(window, "Новое отверстие")
        status(window, "Ø 20 мм: 1 шт.")
        expect_line_annotations(0)
        button(window, "Отменить изменение").iface_invoke.Invoke()
        status(window, "Изменение отменено")
        status(window, "Круговых элементов нет.")
        expect_line_annotations(1)
        button(window, "Повторить изменение").iface_invoke.Invoke()
        status(window, "Изменение повторено")
        status(window, "Ø 20 мм: 1 шт.")
        expect_line_annotations(0)
        print("GUI embedded direct edit PASS: circle and LINE annotation cancel/apply/Undo/Redo")
    finally:
        proc.terminate()
        try:
            proc.wait(timeout=5)
        except subprocess.TimeoutExpired:
            proc.kill()


def probe_local_project_archive(executable, restart_executable=None):
    """The main Save button creates snapshots, and Archive opens an older copy."""
    from datetime import UTC, datetime
    import hashlib
    import os
    import uuid

    if restart_executable is not None:
        if restart_executable.parent == executable.parent or not restart_executable.is_file():
            raise RuntimeError("The archive restart must use a separate program directory")
        archive_path = pathlib.Path(os.environ["LOCALAPPDATA"]) / "AI CutPro" / "ProjectArchive"
        prior_names = {p.name for p in archive_path.glob("*.json")}
    corrupt_path = None
    page_fixtures = []
    proc = show_tools([str(executable)], cwd=executable.parent)
    base = "archive-smoke-" + uuid.uuid4().hex[:8]
    first, second = base + "-first", base + "-second"

    def windows():
        roots = [w for w in Desktop(backend="uia").windows(process=proc.pid, visible_only=True)
                 if w.process_id() == proc.pid and w.is_visible()]
        return roots + [w for root in roots for w in root.descendants(control_type="Window")
                        if w.process_id() == proc.pid and w.is_visible()]

    def wait(check, expected):
        for _ in range(60):
            found = check()
            if found:
                return found
            if proc.poll() is not None:
                break
            time.sleep(0.2)
        raise RuntimeError(f"Local project archive GUI: expected {expected}; "
                           f"windows={[w.window_text() for w in windows()]!r}")

    def click(window, name):
        button = wait(lambda: next((b for b in window.descendants(control_type="Button")
                                    if b.window_text() == name and b.is_enabled()), None), name)
        button.iface_invoke.Invoke()

    def status(window, fragment):
        wait(lambda: any(fragment in t.window_text()
                         for t in window.descendants(control_type="Text")), fragment)

    def archive_now():
        return next((w for w in windows() if "Локальный архив проектов" in w.window_text()), None)

    try:
        main = wait(lambda: next((w for w in windows() if w.window_text().startswith("AI CutPro")),
                                 None), "main window")
        def name_field():
            return next((f for f in main.descendants(control_type="Edit")
                         if f.element_info.automation_id == "ProjectNameBox"), None)
        def order_field():
            return next((f for f in main.descendants(control_type="Edit")
                         if f.element_info.automation_id == "ProjectOrderBox"), None)

        first_order, second_order = "ORD-0007/A", "ORD-0700/B"
        for label, order in ((first, first_order), (second, second_order)):
            field = wait(name_field, "project name")
            field.iface_value.SetValue(label)
            wait(lambda: field.iface_value.CurrentValue == label, label)
            order_edit = wait(order_field, "order number")
            order_edit.iface_value.SetValue(order)
            wait(lambda: order_edit.iface_value.CurrentValue == order, order)
            click(main, "Сохранить")
            status(main, f"Снимок проекта «{label}» сохранён в локальном архиве.")
        if restart_executable is not None:
            snapshots = {p: hashlib.sha256(p.read_bytes()).hexdigest() for p in archive_path.glob("*.json")
                         if p.name not in prior_names}
            if len(snapshots) != 2:
                raise RuntimeError("Expected two independent snapshots in the user archive")
            main.set_focus()
            main.type_keys("%{F4}")
            if proc.wait(timeout=12) != 0:
                raise RuntimeError("The first run did not close normally")
            # A syntactically valid archive identifier with invalid JSON. Create only
            # this test-owned record; never alter either real saved snapshot.
            stem = datetime.now(UTC).strftime("%Y%m%dT%H%M%S%f") + "0Z-" + uuid.uuid4().hex
            fixture = archive_path / (stem + ".json")
            corrupt_bytes = b'{"project":'
            with fixture.open("xb") as stream:
                corrupt_path = fixture
                stream.write(corrupt_bytes)
            proc = show_tools([str(restart_executable)], cwd=restart_executable.parent)
            main = wait(lambda: next((w for w in windows() if w.window_text().startswith("AI CutPro")), None),
                        "main window on second launch")
            replacement_name = wait(name_field, "project name on second launch").iface_value.CurrentValue
            if replacement_name in (first, second):
                raise RuntimeError("The old working document remained active instead of a fresh launch")
            print("GUI local project archive restart: closed first process and opened the other program directory")
        click(main, "Архив")
        archive = wait(archive_now, "archive window")
        if corrupt_path is not None:
            status(archive, "Не удалось прочитать: 1.")
        def item(label):
            return next((row for row in archive.descendants(control_type="ListItem")
                         if label in row.window_text() or
                         any(label in t.window_text() for t in row.descendants(control_type="Text"))), None)
        wait(lambda: item(second), second)
        older = wait(lambda: item(first), first)
        older.click_input()
        search = wait(lambda: next((f for f in archive.descendants(control_type="Edit")
                                    if f.element_info.automation_id == "ArchiveSearchBox"), None),
                      "archive search")
        search.iface_value.SetValue(second.upper())
        wait(lambda: item(second) and not item(first), "only the second matching project")
        wait(lambda: not any(b.is_enabled() for b in archive.descendants(control_type="Button")
                             if b.window_text() in ("Открыть копию проекта", "Сохранить копию в файл")), "stale selection disabled")
        search.iface_value.SetValue("archive-smoke-no-match-" + base)
        status(archive, "Нет совпадений на этой странице.")
        if restart_executable is not None:
            first_file = next(file for file in snapshots if first.encode("ascii") in file.read_bytes())
            saved_day = datetime.strptime(first_file.name[:15], "%Y%m%dT%H%M%S").replace(tzinfo=UTC).astimezone()
            search.iface_value.SetValue(first_order.lower() + " 1900-01-01")
            status(archive, "Нет совпадений на этой странице.")
            search.iface_value.SetValue(first_order.lower() + " " + saved_day.strftime("%Y-%m-%d"))
            wait(lambda: item(first) and not item(second), "combined order and date for the exact older snapshot")
        else:
            search.iface_value.SetValue(first.upper())
            wait(lambda: item(first) and not item(second), "only the older matching project")
        item(first).click_input()
        if restart_executable is not None:
            click(archive, "Выбрать базовый снимок")
            status(archive, "Базовый снимок: " + first)
            search.iface_value.SetValue(second_order)
            wait(lambda: item(second) and not item(first), "select another version across archive filters")
            wait(lambda: not any(b.is_enabled() for b in archive.descendants(control_type="Button")
                                 if b.window_text() == "Сравнить с базовым"), "stale comparison target disabled")
            item(second).click_input()
            click(archive, "Сравнить с базовым")
            difference = wait(lambda: next((w for w in windows()
                              if "Различия архивных снимков" in w.window_text()), None), "archive comparison")
            status(difference, "Номер заказа: «" + first_order + "» → «" + second_order + "».")
            status(difference, "Ни один снимок не открыт и не изменён.")
            click(difference, "Закрыть сравнение снимков")
            status(archive, "Базовый снимок: " + first)
            click(archive, "Снять выбор")
            status(archive, "Базовый снимок не выбран.")
            search.iface_value.SetValue(first_order)
            wait(lambda: item(first) and not item(second), "restore first snapshot for export")
            item(first).click_input()
            if (name_field().iface_value.CurrentValue != replacement_name or
                    any(hashlib.sha256(file.read_bytes()).hexdigest() != digest
                        for file, digest in snapshots.items())):
                raise RuntimeError("Archive comparison changed active project or saved source bytes")
            print("GUI local archive comparison PASS: two versions across search, original working project and bytes")
            from tempfile import TemporaryDirectory
            from windows_dxf_picker import choose_dxf

            # Exercise the native keyboard picker in this test's own folder.
            # Windows TEMP can use an 8.3 alias containing "~"; type_keys
            # interprets that character as Enter before the filename is typed.
            export_root = pathlib.Path.cwd().resolve() / "dist"
            export_root.mkdir(exist_ok=True)
            with TemporaryDirectory(prefix="aicutpro-archive-export-", dir=export_root) as directory:
                copied = pathlib.Path(directory) / "older-copy.json"
                if any(char in str(copied) for char in "~+^%{}"):
                    raise RuntimeError(f"Native archive test path cannot be typed safely: {copied!s}")
                print(f"Native archive copy target: {copied!s}", flush=True)
                title = "Сохранить копию архивного проекта"
                click(archive, "Сохранить копию в файл")
                choose_dxf(windows, wait, title, copied, key="{ESC}")
                status(main, "Сохранение копии архива отменено.")
                if list(copied.parent.iterdir()) or name_field().iface_value.CurrentValue != replacement_name:
                    raise RuntimeError("Canceling archive copy created a file or replaced the working project")
                click(main, "Архив")
                archive = wait(archive_now, "archive before saving a copy")
                wait(lambda: item(first), "exact older project for export").click_input()
                click(archive, "Сохранить копию в файл")
                choose_dxf(windows, wait, title, copied)
                status(main, f"Копия архивного проекта «{first}» сохранена.")
                expected = next(file.read_bytes() for file in snapshots if first.encode("ascii") in file.read_bytes())
                if (copied.read_bytes() != expected or name_field().iface_value.CurrentValue != replacement_name or
                        any(w.window_text().endswith("Подтверждение смены проекта") for w in windows())):
                    raise RuntimeError("Export did not retain the exact older snapshot or changed the current project")
                click(main, "Открыть проект (.json)")
                choose_dxf(windows, wait, "Открыть рабочий проект AI CutPro", copied)
                status(main, f"Проект «{first}» открыт:")
                wait(lambda: name_field().iface_value.CurrentValue == first, "archive copy reopened as normal JSON")
                wait(lambda: order_field().iface_value.CurrentValue == first_order, "original order in copied JSON")
                print("GUI local project archive order search PASS: combined order and date, leading zeros retained on reopen")
                if any(hashlib.sha256(file.read_bytes()).hexdigest() != digest
                       for file, digest in snapshots.items()):
                    raise RuntimeError("Export or reopen changed a source snapshot")
                print("GUI local project archive export PASS: native cancel, byte-identical copy, ordinary reopen, archive untouched")
            click(main, "Архив")
            archive = wait(archive_now, "archive after exporting a copy")
            wait(lambda: item(first), "exact older project for opening").click_input()
        click(archive, "Открыть копию проекта")
        confirmation = wait(lambda: next((w for w in windows()
                                          if "Подтверждение смены проекта" in w.window_text()), None),
                            "confirmation before replacing current work")
        click(confirmation, "Продолжить без сохранения")
        status(main, f"Открыта копия проекта «{first}». Архивный снимок не изменён.")
        wait(lambda: name_field().iface_value.CurrentValue == first, "original name restored")
        click(main, "Архив")
        archive = wait(archive_now, "archive reopen")
        wait(lambda: item(first) and item(second), "both snapshots remain")
        click(archive, "Закрыть архив")
        print("GUI local project archive PASS: Save twice, open older copy, both versions retained")
        print("GUI local project archive search PASS: case-insensitive, stale selection cleared, no-match and exact copy")
        if restart_executable is not None:
            if any(not p.is_file() or hashlib.sha256(p.read_bytes()).hexdigest() != digest
                   for p, digest in snapshots.items()):
                raise RuntimeError("Opening the old saved project changed or lost an archive file")
            print("GUI local project archive restart PASS: two versions persisted across processes and directories")
            if corrupt_path.read_bytes() != corrupt_bytes:
                raise RuntimeError("The invalid snapshot was overwritten while opening a valid project")
            print("GUI local project archive damaged snapshot PASS: reported, unchanged, valid versions available")
            # Use two real app-written snapshots. Copies of the newer one use
            # test-owned IDs so the originals are beyond the first thirty.
            payload = next(p.read_bytes() for p in snapshots if second.encode("ascii") in p.read_bytes())
            for index in range(30):
                path = archive_path / f"20800101T010000{index:07d}Z-{uuid.uuid4().hex}.json"
                with path.open("xb") as file:
                    page_fixtures.append(path)
                    file.write(payload)
            click(main, "Архив")
            archive = wait(archive_now, "archive with earlier page")
            status(archive, "Страница 1 из")
            status(archive, "Показано снимков: 30 из 30.")
            field = wait(lambda: next((f for f in archive.descendants(control_type="Edit")
                                        if f.element_info.automation_id == "ArchiveSearchBox"), None),
                         "page-bound archive search")
            field.iface_value.SetValue(first.upper())
            status(archive, "Нет совпадений на этой странице.")
            click(archive, "Искать по всему архиву")
            status(archive, "Совпадений во всём архиве: 1.")
            status(archive, "Не удалось прочитать: 1.")
            wait(lambda: item(first) and not item(second), "unique older project in global results")
            item(first).click_input()
            field.iface_value.SetValue(first.upper() + " 1900-01-01")
            status(archive, "Нет совпадений на этой странице.")
            wait(lambda: not any(b.is_enabled() for b in archive.descendants(control_type="Button")
                                 if b.window_text() in ("Открыть копию проекта", "Сохранить копию в файл")),
                 "stale global selection cleared")
            click(archive, "Искать по всему архиву")
            status(archive, "Совпадений во всём архиве: 0.")
            if item(first) or item(second):
                raise RuntimeError("The empty archive-wide result retained a stale project")
            field.iface_value.SetValue(second.lower())
            click(archive, "Искать по всему архиву")
            status(archive, "Совпадений во всём архиве: 31.")
            status(archive, "Страница 1 из 2")
            click(archive, "Более старые")
            status(archive, "Страница 2 из 2")
            wait(lambda: item(second) and not item(first), "last global result")
            field.iface_value.SetValue(first.upper())
            status(archive, "Нет совпадений на этой странице.")
            print("GUI local archive wide search PASS: older snapshot, corrupt file, no-match and stale selection")
            click(archive, "Более старые")
            status(archive, "Страница 2 из")
            status(archive, "Не удалось прочитать: 1.")
            wait(lambda: item(first) and not item(second), "original older copy resolved on page 2")
            item(first).click_input()
            click(archive, "Более новые")
            status(archive, "Страница 1 из")
            wait(lambda: not any(b.is_enabled() for b in archive.descendants(control_type="Button")
                                 if b.window_text() in ("Открыть копию проекта", "Сохранить копию в файл")), "stale page selection cleared")
            click(archive, "Более старые")
            status(archive, "Страница 2 из")
            wait(lambda: item(first), "exact older project").click_input()
            click(archive, "Открыть копию проекта")
            confirmation = wait(lambda: next((w for w in windows()
                                                if "Подтверждение смены проекта" in w.window_text()), None),
                                "confirmation for a copy on an older page")
            click(confirmation, "Продолжить без сохранения")
            wait(lambda: archive_now() is None, "older page dialog closed")
            status(main, f"Открыта копия проекта «{first}». Архивный снимок не изменён.")
            if any(hashlib.sha256(p.read_bytes()).hexdigest() != digest for p, digest in snapshots.items()):
                raise RuntimeError("Browsing old pages changed a snapshot")
            if corrupt_path.read_bytes() != corrupt_bytes or any(p.read_bytes() != payload for p in page_fixtures):
                raise RuntimeError("Browsing old pages changed test-owned archive records")
            print("GUI local project archive pages PASS: older exact snapshot, stale selection cleared, originals intact")

    finally:
        if proc.poll() is None:
            proc.terminate()
            try:
                proc.wait(timeout=5)
            except subprocess.TimeoutExpired:
                proc.kill()
        if corrupt_path is not None:
            corrupt_path.unlink(missing_ok=True)
        for path in page_fixtures:
            path.unlink(missing_ok=True)


def probe_installed_build_info(main):
    """Match the running installed EXE to the exact Actions run and commit."""
    import os
    expected_number = "Сборка №" + os.environ["GITHUB_RUN_NUMBER"]
    expected_commit = os.environ["GITHUB_SHA"]

    def wait(check, expected):
        for _ in range(50):
            if found := check():
                return found
            time.sleep(0.2)
        raise RuntimeError("Installed Preview build information: missing " + expected)

    def dialog_now():
        windows = Desktop(backend="uia").windows() + main.descendants(control_type="Window")
        return next((w for w in windows if w.process_id() == main.process_id()
                     and w.window_text() == "AI CutPro | О сборке" and w.is_visible()), None)

    def button(window, title):
        return next((b for b in window.descendants(control_type="Button")
                     if b.window_text() == title and b.is_visible()), None)

    wait(lambda: button(main, "О сборке"), "build information button").iface_invoke.Invoke()
    dialog = wait(dialog_now, "build information window")
    wait(lambda: any(t.window_text() == expected_number
                     for t in dialog.descendants(control_type="Text")), expected_number)
    revision = wait(lambda: next((e for e in dialog.descendants(control_type="Edit")
                                  if e.element_info.automation_id == "BuildRevisionBox"), None), "revision")
    if revision.iface_value.CurrentValue != expected_commit:
        raise RuntimeError("Installed Preview reported a different Git revision")
    wait(lambda: button(dialog, "Закрыть"), "close build information").iface_invoke.Invoke()
    wait(lambda: dialog_now() is None, "build information window closed")
    print("GUI installed Preview build info PASS: exact Actions number and full commit from the running executable")


def probe_preview_activation_request(executable):
    """Test local request export and cancellation from the installed Preview."""
    import json
    import os
    import tempfile
    from uuid import UUID
    from windows_dxf_picker import choose_dxf

    identity = pathlib.Path(os.environ["LOCALAPPDATA"]) / "AI CutPro" / "PreviewActivation" / "installation.json"

    def previous_identity():
        return identity.read_bytes() if identity.exists() else None

    before = previous_identity()
    # Other native Save tests use the checkout's dist directory. The runner's
    # TEMP can have 8.3 aliases and metacharacters (such as "~" in a user name)
    # that the keyboard harness does not type literally. Keep the saved
    # paths unique but under the same known native-picker test location.
    dist = (pathlib.Path.cwd() / "dist").resolve()
    dist.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix="preview-request-", dir=dist) as directory:
        output = pathlib.Path(directory) / "preview-request.json"
        second = pathlib.Path(directory) / "preview-second.json"
        process = show_tools([str(executable)], cwd=executable.parent)

        def windows():
            roots = [w for w in Desktop(backend="uia").windows(process=process.pid, visible_only=True)
                     if w.process_id() == process.pid and w.is_visible()]
            return roots + [w for root in roots for w in root.descendants(control_type="Window")
                            if w.process_id() == process.pid and w.is_visible()]

        def wait(check, description):
            for _ in range(60):
                if result := check():
                    return result
                if process.poll() is not None:
                    break
                time.sleep(0.2)
            raise RuntimeError(f"Preview activation request: missing {description}")

        def invoke(window, title):
            wait(lambda: next((b for b in window.descendants(control_type="Button")
                if b.window_text() == title and b.is_enabled()), None), title).iface_invoke.Invoke()

        def visible(window, text):
            wait(lambda: any(text in t.window_text() for t in window.descendants(control_type="Text")), text)

        try:
            main = wait(lambda: next((w for w in windows() if "AI CutPro" in w.window_text()), None), "main")
            invoke(main, "О сборке")
            dialog = wait(lambda: next((w for w in windows() if w.window_text() == "AI CutPro | О сборке"), None), "about")
            visible(dialog, "Он не отправляется и не активирует программу.")
            action = "Сохранить пробный запрос активации"
            native_title = "Сохранить пробный офлайн-запрос"
            invoke(dialog, action)
            choose_dxf(windows, wait, native_title, output, key="{ESC}")
            visible(dialog, "Сохранение пробного запроса отменено.")
            if output.exists() or previous_identity() != before:
                raise RuntimeError("Cancel created a request or changed the installation identity.")
            saved = []
            for path in (output, second):
                invoke(dialog, action)
                choose_dxf(windows, wait, native_title, path)
                visible(dialog, "Пробный запрос сохранён. Ничего не отправлено. Preview не активирован.")
                saved.append(json.loads(path.read_bytes()))
            for request in saved:
                if (set(request) != {"product", "schema", "installationId", "requestId"}
                        or request["product"] != "AI-CutPro" or request["schema"] != 1
                        or not UUID(request["installationId"]).int or not UUID(request["requestId"]).int):
                    raise RuntimeError("Unexpected or invalid request fields")
            disk_id = json.loads(identity.read_bytes())["installationId"]
            if (saved[0]["installationId"] != disk_id or saved[1]["installationId"] != disk_id
                    or saved[0]["requestId"] == saved[1]["requestId"]
                    or (before is not None and before != identity.read_bytes())):
                raise RuntimeError("Unstable installation ID or repeated request ID")
            invoke(dialog, "Закрыть")
            print("GUI Preview offline request PASS: native cancel, two local files, stable ID and no activation")
        finally:
            process.terminate()
            try:
                process.wait(timeout=5)
            except subprocess.TimeoutExpired:
                process.kill()
                process.wait(timeout=5)


def main() -> None:
    # GitHub-hosted Windows consoles can default to a legacy codepage; the
    # Russian title is valid UI data and must not make logging fail.
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8", errors="backslashreplace")
    if hasattr(sys.stderr, "reconfigure"):
        sys.stderr.reconfigure(encoding="utf-8", errors="backslashreplace")
    executable = pathlib.Path(sys.argv[1]).resolve()
    screenshot = pathlib.Path(sys.argv[2]).resolve()
    if not executable.is_file():
        raise RuntimeError(f"Executable not found: {executable}")
    if len(sys.argv) > 3 and sys.argv[3] == "--preview-activation-request":
        probe_preview_activation_request(executable)
        return
    if len(sys.argv) > 3 and sys.argv[3] == "--local-project-archive":
        restart = pathlib.Path(sys.argv[4]).resolve() if len(sys.argv) > 4 else None
        probe_local_project_archive(executable, restart_executable=restart)
        return
    if len(sys.argv) > 3 and sys.argv[3] == "--dxf-quarter-turn":
        probe_dxf_contour_screen(executable, quarter_turn=True)
        return
    if len(sys.argv) > 3 and sys.argv[3] == "--dxf-source-quantities":
        probe_dxf_batch_screen(executable, quantities=True)
        return
    if len(sys.argv) > 3 and sys.argv[3] == "--dxf-source-orientation":
        probe_dxf_batch_screen(executable, orientations=True)
        return
    if len(sys.argv) > 3 and sys.argv[3] == "--dxf-layout-recipe":
        probe_dxf_batch_screen(executable, layout_recipe=True)
        return
    if len(sys.argv) > 3 and sys.argv[3] == "--dxf-free-rectangles":
        probe_dxf_batch_screen(executable, free_rectangles=True)
        return
    if len(sys.argv) == 5 and sys.argv[3] == "--dxf-real-copy-focus":
        probe_dxf_batch_screen(executable, real_batch_audit=pathlib.Path(sys.argv[4]).resolve())
        return
    if len(sys.argv) > 3 and sys.argv[3] == "--dxf-height-rows":
        probe_dxf_batch_screen(executable, height_rows=True)
        return
    if len(sys.argv) > 3 and sys.argv[3] == "--dxf-batch":
        probe_dxf_batch_screen(executable)
        return
    if len(sys.argv) > 3 and sys.argv[3] == "--line-crossing":
        probe_line_crossing(executable)
        return
    if len(sys.argv) > 3 and sys.argv[3] == "--gap-native":
        screenshot.parent.mkdir(parents=True, exist_ok=True)
        probe_single_line_gap(executable, native_roundtrip=True)
        return
    if len(sys.argv) > 3 and sys.argv[3] == "--metadata-native":
        probe_native_dxf_refusal(executable, metadata=True)
        return
    if len(sys.argv) == 5 and sys.argv[3] == "--platez-native":
        probe_native_dxf_refusal(executable, platez_source=sys.argv[4])
        return
    if len(sys.argv) == 5 and sys.argv[3] == "--m5-base-native":
        probe_native_m5_base_r2004(executable, sys.argv[4])
        return
    if len(sys.argv) > 3 and sys.argv[3] == "--legacy-dxf-native":
        probe_native_legacy_dxf(executable)
        return
    if len(sys.argv) > 3 and sys.argv[3] == "--binary-dxf-native":
        probe_native_dxf_refusal(executable, binary=True)
        return
    if len(sys.argv) > 3 and sys.argv[3] == "--foreign-format-native":
        probe_native_dxf_refusal(executable)
        return
    if len(sys.argv) > 3 and sys.argv[3] == "--duplicate-native":
        screenshot.parent.mkdir(parents=True, exist_ok=True)
        probe_exact_line_repair(executable, native_roundtrip=True)
        return
    if len(sys.argv) > 3 and sys.argv[3] == "--embedded-native":
        screenshot.parent.mkdir(parents=True, exist_ok=True)
        probe_embedded_project_file(executable, native_roundtrip=True)
        return
    if len(sys.argv) > 3 and sys.argv[3] == "--sidebar-layout":
        verify_layout(executable)
        return
    process = show_tools([str(executable)], cwd=executable.parent)
    try:
        for _ in range(30):
            if process.poll() is not None:
                raise RuntimeError(
                    f"AI CutPro exited before showing window: {process.returncode}")
            try:
                windows = Desktop(backend="uia").windows()
                matches = [
                    w for w in windows
                    if "AI CutPro" in w.window_text()
                    and w.process_id() == process.pid
                ]
                if matches:
                    window = matches[0]
                    if not window.is_visible():
                        raise RuntimeError("AI CutPro UIA window is not visible")
                    rect = window.rectangle()
                    if rect.width() < 900 or rect.height() < 600:
                        raise RuntimeError("AI CutPro main window is not laid out")
                    # Verify the actual launched process rather than any stale
                    # window with the same title from a previous CI attempt.
                    if window.process_id() != process.pid:
                        raise RuntimeError("UIA window is owned by another process")
                    screenshot.parent.mkdir(parents=True, exist_ok=True)
                    capture = window.capture_as_image()
                    if capture.width < 900 or capture.height < 600:
                        raise RuntimeError("Captured GUI dimensions are too small")
                    capture.save(screenshot)
                    if len(sys.argv) > 3 and sys.argv[3] == "--verify-build-info":
                        probe_installed_build_info(window)
                    probe_tab_navigation(window)
                    probe_malformed_dxf(executable)
                    probe_broken_dxf_pair(executable)
                    probe_mixed_dxf_layout(executable)
                    probe_mixed_dxf_layout(executable, spatial=True)
                    probe_dxf_contour_screen(executable)
                    probe_native_dxf_roundtrip(executable)
                    probe_ambiguous_dxf_header(executable)
                    probe_ambiguous_dxf_header(executable, units=True)
                    probe_exact_line_repair(executable)
                    probe_single_line_gap(executable)
                    probe_single_line_gap(executable, branch=True)
                    probe_open_contour_layer(executable)
                    probe_selected_dxf_line(executable)
                    probe_project_file(executable)
                    probe_embedded_project_file(executable)
                    probe_embedded_direct_edit(executable)
                    print(
                        f"GUI smoke passed: title={window.window_text()!r}, "
                        f"pid={process.pid}, handle={window.handle}, "
                        f"size={capture.width}x{capture.height}, screenshot={screenshot}"
                    )
                    return
            except Exception as exc:
                if screenshot.is_file():
                    raise RuntimeError("GUI interaction failed after screenshot: " + str(exc)) from exc
                print(f"UIA probe not ready: {exc}")
            time.sleep(1)
        raise RuntimeError("AI CutPro UIA main window not discovered within 30s")
    finally:
        process.terminate()
        try:
            process.wait(timeout=5)
        except subprocess.TimeoutExpired:
            process.kill()


if __name__ == "__main__":
    main()

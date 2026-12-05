using System.Text;

namespace AICutPro.Core;

/// <summary>Simplified Chinese DXF help; drawing text, coordinates and codes stay unchanged.</summary>
public static class DxfDiagnosticChinese
{
    public sealed record Help(string Title, string Explanation, string Advice);

    private static readonly Dictionary<string, Help> Entries = new(StringComparer.Ordinal)
    {
        ["DXF-1001"] = new("文件为空或过大", "预览仅支持 1 字节至 8 MB 的 DXF 文件。", "检查源文件。更改其他格式的扩展名不会生成 DXF。"),
        ["DXF-1002"] = new("二进制或不支持的 DXF 格式", "当前仅支持文本 DXF，无法读取二进制文件。", "不要只改扩展名。请从原 CAD 软件导出文本 DXF。"),
        ["DXF-1003"] = new("DXF 结构损坏", "文件可能被截断、组码配对无效，或缺少必要坐标。", "保留原文件。ENTITIES 中的组码配对中断时，诊断仅显示中断之前完整读取的实体；不会重建缺失数据。"),
        ["DXF-1004"] = new("文本编码无效", "文本包含无效字节或使用了不支持的代码页。", "检查文件的编码声明。程序不会猜测未经验证的编码。"),
        ["DXF-1005"] = new("DXF 读取不完整", "仅显示能够读取的实体；不会自动重建缺失几何。", "检查源文件或获取完整 DXF。不要将此诊断预览用于生产。"),
        ["DXF-1006"] = new("DXF 文件头存在歧义", "文件头不完整，或版本、代码页声明存在重复、冲突或格式错误。", "重新导出只含一个完整 HEADER 段的 DXF。程序不会猜测编码。"),
        ["DXF-1007"] = new("文件不是 DXF", "文件标识表明它是其他格式。修改扩展名并不转换格式。", "选择原始文本 DXF。此文件未被修改，也不适用 DXF 恢复。"),
        ["DXF-1008"] = new("声明编码与实际编码不符", "文件按 BOM 或版本规则解码，但 DXF 的编码声明与之冲突。能预览不等于验证了原始文本。", "保留原文件。另行导出文件头与编码一致的文本 DXF，再重新打开。"),
        ["DXF-1099"] = new("DXF 读取错误", "导入错误尚无更具体的诊断代码。", "保留原文件和原始技术信息。在验证前不要将此图用于切割。"),
        ["DXF-2001"] = new("预览信息", "已显示识别到的实体，但这不能确认图纸完整或可用于加工。", "检查其他诊断记录、图纸尺寸和单位。"),
        ["DXF-2002"] = new("DXF 单位声明无效", "$INSUNITS 重复，或组码 70 没有唯一的整数值，无法验证比例。", "在原 CAD 软件中明确设置单位并重新导出，不要猜测比例。"),
        ["DXF-2003"] = new("已排除图纸空间实体", "该实体属于图纸布局而非模型，未加入零件预览。", "在原图的“模型”选项卡确认所需几何并单独导出。当前文件仅供诊断。"),
        ["DXF-2004"] = new("不支持此 DXF 实体类型", "导入器不支持该类型，因此未在预览中显示。不能据此认定文件损坏。", "在技术详情中查看实体类型，另行导出包含受支持二维实体的 DXF。不要根据预览重建省略的几何。"),
        ["DXF-2005"] = new("无法验证平面几何", "不支持该实体的高度、厚度或空间方向。已排除该实体，未投影到 XY 平面。", "在原 CAD 中检查模型平面。若需要平面零件，另行准备二维 DXF 并核对尺寸。"),
        ["DXF-2006"] = new("已排除有宽度的多段线", "多段线宽度不为零。导入器不会以中心线代替其边界。", "确认零件边界，另行导出轮廓明确的平面 DXF。程序不会自动清除宽度。"),
        ["DXF-2007"] = new("DXF 版本未经验证", "$ACADVER 不在已识别的版本列表中。可读几何仅用于诊断。", "从原 CAD 软件导出采用已验证版本的文本 DXF。不要手动修改 $ACADVER。"),
        ["GEO-3001"] = new("开放路径：需要确认用途", "路径可能是有意保留的开口，也可能是零件轮廓断裂。仅凭图形不能判断。", "先确认用途。只有以毫米为单位、由 LINE 组成的独立外轮廓才能尝试单处间隙检查；查看结果后再确认是否闭合。"),
        ["GEO-3002"] = new("轮廓包含重复线段", "检测到重复线段，能否删除完全重复的线段需要单独验证。", "在预览中检查重合的边和顶点。对由 LINE 组成的独立闭合轮廓，可检查完全重复的 LINE，不会自动处理其他重合。"),
        ["GEO-3003"] = new("轮廓相交", "边界相交、接触或自相交。", "在预览中检查轮廓和孔。不会自动修复交点，不要使用此图切割。"),
        ["GEO-3004"] = new("孔的位置无效", "孔未严格位于一个零件内部，或与其他孔接触。", "检查孔的位置和尺寸。仅对已验证的几何开放单个圆的编辑。"),
        ["GEO-3005"] = new("轮廓连接存在歧义", "轮廓有分支或存在多种连接方式，不能据此认定任何线段多余。", "检查所报告的图层并确定正确的连接。不要将线段当作重复项直接删除，也不要自动闭合。"),
        ["GEO-3006"] = new("LINE 长度未超过连接公差", "线段端点不同，但在当前连接公差下无法验证它是一条独立边。", "核对原图的线段长度和已选公差。几何与设置均未修改。"),
        ["GEO-3099"] = new("几何预检未通过", "预检无法确认几何适合后续处理。", "在预览中检查原 DXF 和原始技术信息。CAM 和切割仍不可用。"),
    };
    public static IReadOnlyCollection<string> Codes => Entries.Keys;
    public static Help For(string code) => Entries.GetValueOrDefault(code)
        ?? new("未分类的诊断", "没有对应的中文诊断说明。", "保留原文件并查看原始技术信息。");

    public static string Severity(DxfDiagnosticSeverity severity) => severity switch
    {
        DxfDiagnosticSeverity.Error => "错误：验证未通过",
        DxfDiagnosticSeverity.Warning => "警告",
        DxfDiagnosticSeverity.Information => "信息：不表示可切割",
        _ => throw new ArgumentOutOfRangeException(nameof(severity))
    };

    private static string Location(DxfDiagnosticFinding item)
    {
        if (item.LineCrossing is { } cross)
            return FormattableString.Invariant($"LINE #{cross.FirstNumber} 与 #{cross.SecondNumber} 相交：({cross.Position.X:0.#########}; {cross.Position.Y:0.#########}) mm。");
        if (item.CirclePlacement is { } circle)
        {
            var details = FormattableString.Invariant($"原始 CIRCLE #{circle.CircleNumber}：圆心 ({circle.Original.Center.X:G17}; {circle.Original.Center.Y:G17}) mm，直径 {2 * circle.Original.Radius:G17} mm。拟议圆心 ({circle.RequestedCenter.X:G17}; {circle.RequestedCenter.Y:G17}) mm，直径 {circle.RequestedDiameterMm:G17} mm。未应用更改。");
            return details + (circle.ContactRingNumber is { } ring
                ? FormattableString.Invariant($"拟议圆与已验证轮廓 #{ring} 相切或相交，未标明接触点。")
                : "拟议圆会改变孔或嵌套轮廓的归属。");
        }
        if (item.LinePair is { } pair)
            return FormattableString.Invariant($"问题坐标：({pair.KeptLine.Start.X:G17}; {pair.KeptLine.Start.Y:G17}) → ({pair.KeptLine.End.X:G17}; {pair.KeptLine.End.Y:G17}) mm；LINE #{pair.KeptNumber} 与 #{pair.RemovedNumber}。");
        if (item.SourcePairStop is { CodeLine: > 0 } stop)
            return FormattableString.Invariant($"源 DXF：组码位于第 {stop.CodeLine} 行。问题坐标：未知。");
        return item.FirstEntityRecordLine is > 0
            ? FormattableString.Invariant($"源 DXF：首个受影响实体始于第 {item.FirstEntityRecordLine} 行。问题坐标：未知。")
            : "问题坐标：未知。";
    }

    private static string Repair(DxfDiagnosticFinding item) => item.Help.Code switch
    {
        "DXF-1003" => "组码配对中断时仅供诊断，不会重建缺失数据。",
        "DXF-1005" => "不完整图纸不能编辑或导出为 DXF。",
        "DXF-1008" or "DXF-2007" => "仅供诊断，不能编辑、替换文件头或导出 DXF。",
        "DXF-1007" => "DXF 恢复不适用于其他格式。",
        "GEO-3001" => "仅在外轮廓明确时才可单处间隙检查，并且必须确认。",
        "GEO-3002" when item.LinePair is not null => "已发现完全重复的线段。删除前请验证拓扑并确认。",
        "GEO-3004" when item.CirclePlacement is not null => "请更换圆心或直径后重新验证。未自动修正。",
        "GEO-3005" => "无法自动修复，请先确定正确的连接。",
        _ => "无法自动修复。"
    };

    public static string Describe(DxfDiagnosticFinding item)
    {
        var help = For(item.Help.Code);
        return $"类别：{Severity(item.Severity)}\n图层：{item.Layer ?? "未知"}\n{Location(item)}\n" +
            $"原因：{help.Explanation}\n处理建议：{help.Advice}\n修复选项：{Repair(item)}\n技术详情（原文）：{item.TechnicalMessage}";
    }

    public static string Format(IReadOnlyList<DxfDiagnosticFinding> findings, DxfDiagnosticSeverity? filter = null, string? query = null)
    {
        var selected = DxfDiagnosticReport.Select(findings, filter, query);
        var report = new StringBuilder("AI CutPro | DXF 诊断\n本地报告，不表示可切割。\n");
        report.Append("类别：").AppendLine(filter is { } severity ? Severity(severity) : "全部");
        var normalized = string.Join(" ", (query ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (normalized.Length > 0) report.Append("搜索：").AppendLine(normalized);
        report.AppendLine(FormattableString.Invariant($"报告显示 {selected.Length} 条，共 {findings.Count} 条。"));
        foreach (var item in selected)
        {
            report.AppendLine().Append(item.Help.Code).Append(": ").AppendLine(For(item.Help.Code).Title);
            report.AppendLine(Describe(item));
        }
        return report.ToString();
    }
}

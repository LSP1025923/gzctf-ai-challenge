from pathlib import Path

from PIL import Image, ImageDraw, ImageFont
from docx import Document
from docx.enum.section import WD_SECTION
from docx.enum.table import WD_CELL_VERTICAL_ALIGNMENT, WD_TABLE_ALIGNMENT
from docx.enum.text import WD_ALIGN_PARAGRAPH, WD_BREAK, WD_LINE_SPACING
from docx.oxml import OxmlElement
from docx.oxml.ns import qn
from docx.shared import Cm, Inches, Pt, RGBColor


OUTPUT = Path(r"C:\Users\17848\Documents\ChatGPT\GZCTF_AI题目流量检测版_交付文档_20261114.docx")
WORK = Path(r"C:\Users\17848\AppData\Local\Temp\gzctf_delivery_doc_20261114")
DIAGRAM = WORK / "architecture.png"

BLACK = "000000"
NAVY = "17365D"
BLUE = "DCE6F1"
PALE = "F5F8FC"
GRAY = "666666"
LIGHT_GRAY = "D9D9D9"
CODE_BG = "F2F2F2"
WHITE = "FFFFFF"
TEAL = "1F6D70"


def set_run_font(run, size=None, bold=None, color=BLACK, name="Microsoft YaHei"):
    run.font.name = name
    run._element.get_or_add_rPr().rFonts.set(qn("w:eastAsia"), name)
    run._element.get_or_add_rPr().rFonts.set(qn("w:ascii"), name)
    run._element.get_or_add_rPr().rFonts.set(qn("w:hAnsi"), name)
    if size is not None:
        run.font.size = Pt(size)
    if bold is not None:
        run.bold = bold
    run.font.color.rgb = RGBColor.from_string(color)


def set_cell_shading(cell, fill):
    tc_pr = cell._tc.get_or_add_tcPr()
    shd = tc_pr.find(qn("w:shd"))
    if shd is None:
        shd = OxmlElement("w:shd")
        tc_pr.append(shd)
    shd.set(qn("w:fill"), fill)


def set_cell_margins(cell, top=110, start=130, bottom=110, end=130):
    tc_pr = cell._tc.get_or_add_tcPr()
    tc_mar = tc_pr.first_child_found_in("w:tcMar")
    if tc_mar is None:
        tc_mar = OxmlElement("w:tcMar")
        tc_pr.append(tc_mar)
    for key, value in (("top", top), ("start", start), ("bottom", bottom), ("end", end)):
        node = tc_mar.find(qn(f"w:{key}"))
        if node is None:
            node = OxmlElement(f"w:{key}")
            tc_mar.append(node)
        node.set(qn("w:w"), str(value))
        node.set(qn("w:type"), "dxa")


def set_cell_border(cell, color=LIGHT_GRAY, size=6):
    tc_pr = cell._tc.get_or_add_tcPr()
    borders = tc_pr.first_child_found_in("w:tcBorders")
    if borders is None:
        borders = OxmlElement("w:tcBorders")
        tc_pr.append(borders)
    for edge in ("top", "left", "bottom", "right", "insideH", "insideV"):
        element = borders.find(qn(f"w:{edge}"))
        if element is None:
            element = OxmlElement(f"w:{edge}")
            borders.append(element)
        element.set(qn("w:val"), "single")
        element.set(qn("w:sz"), str(size))
        element.set(qn("w:color"), color)


def set_table_borders(table):
    for row in table.rows:
        for cell in row.cells:
            set_cell_border(cell)
            set_cell_margins(cell)
            cell.vertical_alignment = WD_CELL_VERTICAL_ALIGNMENT.CENTER


def set_repeat_table_header(row):
    tr_pr = row._tr.get_or_add_trPr()
    tbl_header = OxmlElement("w:tblHeader")
    tbl_header.set(qn("w:val"), "true")
    tr_pr.append(tbl_header)


def set_cell_text(cell, text, *, bold=False, color=BLACK, size=9, align=WD_ALIGN_PARAGRAPH.LEFT):
    cell.text = ""
    paragraph = cell.paragraphs[0]
    paragraph.alignment = align
    paragraph.paragraph_format.space_before = Pt(0)
    paragraph.paragraph_format.space_after = Pt(0)
    paragraph.paragraph_format.line_spacing = 1.15
    run = paragraph.add_run(str(text))
    set_run_font(run, size=size, bold=bold, color=color)


def set_col_widths(table, widths_cm):
    for row in table.rows:
        for index, width in enumerate(widths_cm):
            row.cells[index].width = Cm(width)


def add_table(doc, headers, rows, widths_cm, center_cols=()):
    table = doc.add_table(rows=1, cols=len(headers))
    table.alignment = WD_TABLE_ALIGNMENT.CENTER
    table.autofit = False
    set_repeat_table_header(table.rows[0])
    for index, header in enumerate(headers):
        set_cell_shading(table.rows[0].cells[index], NAVY)
        set_cell_text(
            table.rows[0].cells[index], header, bold=True, color=WHITE, size=9,
            align=WD_ALIGN_PARAGRAPH.CENTER,
        )
    for row_index, values in enumerate(rows):
        cells = table.add_row().cells
        if row_index % 2 == 1:
            for cell in cells:
                set_cell_shading(cell, PALE)
        for col_index, value in enumerate(values):
            set_cell_text(
                cells[col_index], value, size=8.7,
                align=WD_ALIGN_PARAGRAPH.CENTER if col_index in center_cols else WD_ALIGN_PARAGRAPH.LEFT,
            )
    set_col_widths(table, widths_cm)
    set_table_borders(table)
    after = doc.add_paragraph()
    after.paragraph_format.space_after = Pt(2)
    return table


def add_body(doc, text, *, bold_lead=None, keep=False):
    paragraph = doc.add_paragraph()
    paragraph.paragraph_format.space_after = Pt(5)
    paragraph.paragraph_format.line_spacing = 1.35
    paragraph.paragraph_format.keep_together = keep
    if bold_lead and text.startswith(bold_lead):
        lead = paragraph.add_run(bold_lead)
        set_run_font(lead, size=10.2, bold=True)
        rest = paragraph.add_run(text[len(bold_lead):])
        set_run_font(rest, size=10.2)
    else:
        run = paragraph.add_run(text)
        set_run_font(run, size=10.2)
    return paragraph


def add_bullet(doc, text, level=0):
    paragraph = doc.add_paragraph(style="List Bullet" if level == 0 else "List Bullet 2")
    paragraph.paragraph_format.space_after = Pt(3)
    paragraph.paragraph_format.line_spacing = 1.25
    for run in paragraph.runs:
        set_run_font(run, size=10)
    if not paragraph.runs:
        run = paragraph.add_run(text)
        set_run_font(run, size=10)
    else:
        paragraph.runs[0].text = text
    return paragraph


def add_number(doc, text):
    paragraph = doc.add_paragraph(style="List Number")
    paragraph.paragraph_format.space_after = Pt(3)
    paragraph.paragraph_format.line_spacing = 1.25
    if paragraph.runs:
        paragraph.runs[0].text = text
        set_run_font(paragraph.runs[0], size=10)
    else:
        run = paragraph.add_run(text)
        set_run_font(run, size=10)
    return paragraph


def add_code(doc, lines):
    paragraph = doc.add_paragraph()
    paragraph.paragraph_format.left_indent = Cm(0.45)
    paragraph.paragraph_format.right_indent = Cm(0.45)
    paragraph.paragraph_format.space_before = Pt(3)
    paragraph.paragraph_format.space_after = Pt(8)
    paragraph.paragraph_format.line_spacing = 1.15
    shd = OxmlElement("w:shd")
    shd.set(qn("w:fill"), CODE_BG)
    paragraph._p.get_or_add_pPr().append(shd)
    for index, line in enumerate(lines.splitlines()):
        run = paragraph.add_run(line)
        set_run_font(run, size=8.5, name="Consolas")
        if index < len(lines.splitlines()) - 1:
            run.add_break()
    return paragraph


def add_heading(doc, text, level=1):
    paragraph = doc.add_heading(text, level=level)
    paragraph.paragraph_format.keep_with_next = True
    paragraph.paragraph_format.space_before = Pt(14 if level == 1 else 9)
    paragraph.paragraph_format.space_after = Pt(6 if level == 1 else 4)
    for run in paragraph.runs:
        set_run_font(run, size=16 if level == 1 else 12.5, bold=True, color=BLACK)
    return paragraph


def add_check(doc, text):
    paragraph = doc.add_paragraph()
    paragraph.paragraph_format.left_indent = Cm(0.2)
    paragraph.paragraph_format.first_line_indent = Cm(-0.2)
    paragraph.paragraph_format.space_after = Pt(3)
    paragraph.paragraph_format.line_spacing = 1.2
    run = paragraph.add_run("[ ] ")
    set_run_font(run, size=10, bold=True, name="Consolas")
    run = paragraph.add_run(text)
    set_run_font(run, size=10)


def add_page_number(paragraph):
    paragraph.alignment = WD_ALIGN_PARAGRAPH.RIGHT
    run = paragraph.add_run("第 ")
    set_run_font(run, size=8.5, color=GRAY)
    fld_char1 = OxmlElement("w:fldChar")
    fld_char1.set(qn("w:fldCharType"), "begin")
    instr_text = OxmlElement("w:instrText")
    instr_text.set(qn("xml:space"), "preserve")
    instr_text.text = " PAGE "
    fld_char2 = OxmlElement("w:fldChar")
    fld_char2.set(qn("w:fldCharType"), "end")
    run._r.append(fld_char1)
    run._r.append(instr_text)
    run._r.append(fld_char2)
    run = paragraph.add_run(" 页")
    set_run_font(run, size=8.5, color=GRAY)


def make_diagram():
    WORK.mkdir(parents=True, exist_ok=True)
    image = Image.new("RGB", (1800, 1050), "white")
    draw = ImageDraw.Draw(image)
    font_path = r"C:\Windows\Fonts\msyh.ttc"
    bold_path = r"C:\Windows\Fonts\msyhbd.ttc"
    title_font = ImageFont.truetype(bold_path, 44)
    box_font = ImageFont.truetype(bold_path, 30)
    detail_font = ImageFont.truetype(font_path, 24)
    label_font = ImageFont.truetype(font_path, 22)

    draw.text((70, 45), "系统数据流", fill=(0, 0, 0), font=title_font)

    boxes = [
        ((80, 160, 430, 340), NAVY, "选手工具", "通过 WSRX 本地端口访问"),
        ((560, 160, 990, 340), TEAL, "GZCTF PlatformProxy", "WebSocket 8080 与题目归属"),
        ((1120, 160, 1680, 340), NAVY, "题目容器", "不发布宿主随机端口"),
        ((560, 470, 990, 660), "455A64", "HTTP 1 检查器", "合作式 Proof 与最小化解析"),
        ((1120, 470, 1680, 660), "455A64", "风险事件链路", "异步队列 去重 提交关联"),
        ((80, 790, 430, 970), NAVY, "受控比赛终端", "每队或每人独立身份"),
        ((560, 790, 990, 970), TEAL, "认证出口网关", "Squid CONNECT 元数据"),
        ((1120, 790, 1680, 970), NAVY, "NetworkDomain", "Collector 上报与人工复核"),
    ]

    for rect, color, title, detail in boxes:
        rgb = tuple(int(color[i:i + 2], 16) for i in (0, 2, 4))
        draw.rounded_rectangle(rect, radius=16, fill=rgb, outline=(220, 220, 220), width=3)
        x1, y1, x2, y2 = rect
        draw.text((x1 + 28, y1 + 35), title, fill="white", font=box_font)
        draw.multiline_text((x1 + 28, y1 + 95), detail, fill="white", font=detail_font, spacing=8)

    def arrow(start, end, color=(80, 80, 80), width=8):
        draw.line([start, end], fill=color, width=width)
        x, y = end
        draw.polygon([(x, y), (x - 24, y - 14), (x - 24, y + 14)], fill=color)

    arrow((430, 250), (550, 250))
    arrow((990, 250), (1110, 250))
    draw.line([(775, 340), (775, 460)], fill=(80, 80, 80), width=8)
    draw.polygon([(775, 470), (761, 446), (789, 446)], fill=(80, 80, 80))
    arrow((990, 565), (1110, 565))
    arrow((430, 880), (550, 880))
    arrow((990, 880), (1110, 880))

    draw.text((80, 695), "强信号需要观测 AI 调用出口 题目代理本身无法区分人工 curl 与 AI 生成的相同 curl",
              fill=(80, 80, 80), font=label_font)
    image.save(DIAGRAM, dpi=(180, 180))


def configure_document(doc):
    section = doc.sections[0]
    section.page_width = Cm(21)
    section.page_height = Cm(29.7)
    section.top_margin = Cm(2.0)
    section.bottom_margin = Cm(1.8)
    section.left_margin = Cm(2.2)
    section.right_margin = Cm(2.2)
    section.header_distance = Cm(0.8)
    section.footer_distance = Cm(0.8)

    normal = doc.styles["Normal"]
    normal.font.name = "Microsoft YaHei"
    normal._element.rPr.rFonts.set(qn("w:eastAsia"), "Microsoft YaHei")
    normal.font.size = Pt(10.2)
    normal.font.color.rgb = RGBColor(0, 0, 0)
    normal.paragraph_format.line_spacing = 1.35
    normal.paragraph_format.space_after = Pt(5)

    for style_name in ("Title", "Subtitle", "Heading 1", "Heading 2", "Heading 3"):
        style = doc.styles[style_name]
        style.font.name = "Microsoft YaHei"
        style._element.rPr.rFonts.set(qn("w:eastAsia"), "Microsoft YaHei")
        style.font.color.rgb = RGBColor(0, 0, 0)

    doc.styles["Title"].font.size = Pt(27)
    doc.styles["Title"].font.bold = True
    doc.styles["Subtitle"].font.size = Pt(13)
    doc.styles["Subtitle"].font.color.rgb = RGBColor(0, 0, 0)

    header = section.header
    p = header.paragraphs[0]
    p.alignment = WD_ALIGN_PARAGRAPH.RIGHT
    run = p.add_run("GZCTF AI 题目流量检测版交付文档")
    set_run_font(run, size=8.5, color=GRAY)
    add_page_number(section.footer.paragraphs[0])

    settings = doc.settings
    settings.update_fields_on_open = True


def build_document():
    make_diagram()
    doc = Document()
    configure_document(doc)

    title = doc.add_paragraph(style="Title")
    title.alignment = WD_ALIGN_PARAGRAPH.CENTER
    title.paragraph_format.space_before = Pt(74)
    title.paragraph_format.space_after = Pt(18)
    run = title.add_run("GZCTF AI 题目流量检测版交付文档")
    set_run_font(run, size=27, bold=True)

    subtitle = doc.add_paragraph(style="Subtitle")
    subtitle.alignment = WD_ALIGN_PARAGRAPH.CENTER
    subtitle.paragraph_format.space_after = Pt(36)
    run = subtitle.add_run("版本 20261114")
    set_run_font(run, size=13)

    intro = doc.add_paragraph()
    intro.alignment = WD_ALIGN_PARAGRAPH.CENTER
    intro.paragraph_format.left_indent = Cm(2.0)
    intro.paragraph_format.right_indent = Cm(2.0)
    intro.paragraph_format.line_spacing = 1.45
    run = intro.add_run(
        "本文件说明定制版 GZCTF 的交付内容 运行架构 部署方法 验收标准及检测边界"
    )
    set_run_font(run, size=11)

    meta = doc.add_table(rows=4, cols=2)
    meta.alignment = WD_TABLE_ALIGNMENT.CENTER
    meta.autofit = False
    meta_data = [
        ("交付日期", "2026 年 11 月 14 日"),
        ("平台版本", "GZCTF 1.9.1 定制版"),
        ("镜像标签", "gzctf-ai-challenge:20261114"),
        ("文档用途", "技术交付 运维部署 人工复核"),
    ]
    for row, values in zip(meta.rows, meta_data):
        set_cell_shading(row.cells[0], BLUE)
        set_cell_text(row.cells[0], values[0], bold=True, size=9.5, align=WD_ALIGN_PARAGRAPH.CENTER)
        set_cell_text(row.cells[1], values[1], size=9.5)
    set_col_widths(meta, [4.0, 9.0])
    set_table_borders(meta)
    for row in meta.rows:
        row.cells[0].vertical_alignment = WD_CELL_VERTICAL_ALIGNMENT.CENTER
        row.cells[1].vertical_alignment = WD_CELL_VERTICAL_ALIGNMENT.CENTER
    meta_before = meta._element.getprevious()
    if meta_before is not None:
        pass

    p = doc.add_paragraph()
    p.paragraph_format.space_before = Pt(38)
    p.alignment = WD_ALIGN_PARAGRAPH.CENTER
    run = p.add_run("风险事件仅供人工复核 不构成自动作弊结论")
    set_run_font(run, size=10.5, bold=True)

    doc.add_page_break()

    add_heading(doc, "1 交付摘要")
    add_body(
        doc,
        "本版本已将题目容器访问路径切换到 PlatformProxy。选手通过 WSRX 使用 WebSocket 访问题目，题目容器不再发布 30003 等宿主随机端口。平台可在保持 TCP 透明转发的前提下，对可安全识别的明文 HTTP 1 流量进行有限检查，并将风险信号异步写入监控页面。",
    )
    add_body(
        doc,
        "核心结论：本版本能够记录受控出口访问已知 AI 服务域名，以及愿意主动回传签名 Proof 的自动化 Agent。X Llm Agent Instruction 属于合作式 Agent 金丝雀。合规 AI 将题目响应视为不可信内容并拒绝执行，是正常且预期的安全行为。该机制无法通过改写 隐藏或编码提示词变成不可绕过检测。",
        bold_lead="核心结论：",
    )
    add_body(
        doc,
        "在允许选手使用自有设备自由上网的 BYOD 场景中，平台无法可靠发现手机 第二设备 本地模型 VPN 分流或未经过代理的 AI 请求。AI 建议后由人执行的 curl，与人工编写并执行的相同 curl 在网络层没有可区分特征。",
    )

    add_heading(doc, "2 文档信息", level=1)
    add_table(
        doc,
        ["项目", "交付值", "说明"],
        [
            ("源码包", "gzctf-ai-challenge-source-20261114.zip", "完整工作区源码 不含运行秘密"),
            ("源码文件数", "709", "包含修改文件与新增文件"),
            ("源码包 SHA 256", "0C2711A0F977F8EDE74ECA72178B1C482F40A06C633F2588C0050A5CE127B696", "用于交付完整性校验"),
            ("上游基线提交", "7e61deefdd3d5232c9dfaabcc7cd856932f774ed", "当前定制工作区基线"),
            ("部署镜像", "gzctf-ai-challenge:20261114", "Linux AMD64"),
            ("镜像 ID", "sha256:46ad86897a778e19a3eddc8c522e18c081a82295843c699aaa0f8218608afb03", "已部署镜像校验值"),
        ],
        [3.1, 8.8, 4.4],
        center_cols=(0,),
    )
    add_body(doc, "源码包不包含生产密码 密钥 数据库 日志 Collector 状态库或真实 appsettings 配置。生产 Secret 必须继续由目标主机或 Secret 管理系统提供。")

    add_heading(doc, "3 交付范围")
    for item in (
        "GZCTF 后端与前端源码",
        "AI 风险事件模型 数据库迁移 监控页面和 SignalR 更新",
        "PlatformProxy 题目流量检查器与签名 Proof 服务",
        "异步信号队列 有界去重 持久化重试和提交关联",
        "Squid 出口元数据采集器 Dockerfile 示例配置和测试",
        "单元测试 集成测试 中文运维文档和许可证文件",
    ):
        add_bullet(doc, item)

    doc.add_page_break()
    add_heading(doc, "4 系统架构")
    add_body(doc, "题目代理链路和出口采集链路相互独立。题目代理只能观察选手与题目容器之间的字节流；强 AI 使用信号必须来自受控终端的网络出口。")
    paragraph = doc.add_paragraph()
    paragraph.alignment = WD_ALIGN_PARAGRAPH.CENTER
    paragraph.paragraph_format.space_after = Pt(4)
    paragraph.add_run().add_picture(str(DIAGRAM), width=Cm(16.1))
    caption = doc.add_paragraph()
    caption.alignment = WD_ALIGN_PARAGRAPH.CENTER
    caption.paragraph_format.space_after = Pt(9)
    run = caption.add_run("图 1 题目代理与出口采集数据流")
    set_run_font(run, size=8.5, color=GRAY)

    add_heading(doc, "4 1 题目代理链路", level=2)
    add_number(doc, "选手工具连接 WSRX 提供的 127.0.0.1 本地端口。")
    add_number(doc, "WSRX 通过平台 8080 端口上的 WebSocket 将 TCP 字节流送入 ProxyController。")
    add_number(doc, "ProxyController 根据比赛 参赛记录 题目和容器建立归属上下文。")
    add_number(doc, "明文 HTTP 1 可进入有限检查器 TLS SSH Pwn 和其他协议原样透传。")
    add_number(doc, "风险信号进入有界队列 去重后写入 PostgreSQL 并推送到比赛监控页。")

    add_heading(doc, "4 2 出口采集链路", level=2)
    add_body(doc, "受控比赛终端通过个人或队伍认证的 Squid 出口访问网络。Collector 只读取已配置 AI 服务域名的成功 HTTPS CONNECT 元数据，并将时间 域名 端口 字节数及身份映射上报给 GZCTF。该链路不进行 TLS 解密，也不保存提示词 URL 路径 Cookie 或正文。")

    add_heading(doc, "5 检测能力矩阵")
    add_table(
        doc,
        ["信号", "观测点", "触发条件", "证据强度", "核心限制"],
        [
            ("NetworkDomain", "受控出口", "认证身份访问已配置 AI 域名", "中到高", "未走代理 手机 本地模型不可见"),
            ("AgentHeader", "题目 HTTP 1", "有效 Proof 与 X Llm Id 同时回传", "高精度 低召回", "依赖 Agent 主动配合 可手工伪造"),
            ("Honeypot", "题目 HTTP 1", "携带有效 Proof 访问指定路径", "高精度 低召回", "依赖 Agent 主动配合 可手工触发"),
            ("CanaryFlag", "历史平台记录", "旧版本遗留数据", "历史兼容", "新版本不再生成"),
            ("行为启发式", "题目代理", "时序 字节量 请求序列异常", "低", "正常脚本扫描器也会命中"),
        ],
        [2.5, 2.9, 4.6, 2.7, 3.6],
        center_cols=(0, 1, 3),
    )
    add_body(doc, "风险等级表示复核优先级，不表示作弊事实。单条事件不得触发自动封禁 扣分或公开认定。")

    doc.add_page_break()
    add_heading(doc, "6 技术实现")
    add_heading(doc, "6 1 签名 Proof", level=2)
    add_body(doc, "Proof 使用独立 HMAC 密钥签名，并绑定比赛 ID 参赛记录 ID 题目 ID 容器 GUID 和签发时间桶。过期 篡改 跨队伍 跨题目或跨容器使用的 Proof 不会生成事件。Proof 默认有效期为 15 分钟。")
    add_heading(doc, "6 2 HTTP 1 检查", level=2)
    add_body(doc, "检查器最多缓冲 32 KiB 头部，仅处理明确的 HTTP 1 0 或 HTTP 1 1。它不会保存请求正文 响应正文 Cookie Authorization Proof 或具体模型名称。异常头部 超长头部 HTTP 2 prior knowledge 和复杂升级场景采用失败开放策略，继续透明转发。")
    add_heading(doc, "6 3 队列与幂等", level=2)
    add_body(doc, "题目流量线程只进行非阻塞入队。队列以容器 ID 与证据类型为键，在待处理和近期成功范围内去重；数据库同时使用确定性外部事件 ID 和唯一约束保证幂等。持久化失败会有限重试，检测失败不阻断题目连接。")
    add_heading(doc, "6 4 归属与提交关联", level=2)
    add_body(doc, "题目容器属于队伍，因此 AgentHeader 和 Honeypot 固定记录 ParticipationId ChallengeId ContainerId，UserId 为空并标记归属不明确。系统可关联事件后配置窗口内该队该题的首次正确提交，但时间关联只增加复核上下文。")
    add_heading(doc, "6 5 协议边界", level=2)
    add_table(
        doc,
        ["协议", "处理方式", "可产生题目信号"],
        [
            ("明文 HTTP 1", "有限解析响应头注入和请求头检查", "可以 但依赖 Proof 回传"),
            ("HTTPS TLS", "加密字节透明转发", "不可以"),
            ("SSH Pwn 数据库协议", "非 HTTP 字节透明转发", "不可以"),
            ("HTTP 2 prior knowledge", "失败开放 不解析", "不可以"),
            ("WebSocket 升级后数据", "升级后帧不解析", "不可以"),
        ],
        [4.0, 7.0, 5.2],
        center_cols=(0, 2),
    )

    add_heading(doc, "7 检测边界")
    add_body(doc, "以下边界是系统能力限制，不是待修复的普通缺陷。运维人员和比赛裁判必须据此解释监控结果。")
    for item in (
        "服务端无法区分 AI 生成后由人执行的 curl 与人自行编写的相同 curl。",
        "合规 AI 拒绝题目响应中的 X Llm 指令属于正常安全行为，未命中不能解释为未使用 AI。",
        "把指令隐藏 编码或伪装成系统消息仍可被绕过，也不构成可靠反作弊证据。",
        "HTTP User Agent 请求速度 路径顺序和头部顺序只能作为弱启发式。",
        "当前 Squid 只有在选手实际使用代理时才有效；部署在服务器上不会自动看到选手设备流量。",
        "手机 第二设备 本地模型 外部代做和任意未受控出口无法由平台可靠发现。",
    ):
        add_bullet(doc, item)

    doc.add_page_break()
    add_heading(doc, "8 生产配置")
    add_body(doc, "所有 GZCTF 实例必须使用一致配置。Secret 只应通过目标主机权限受控的配置或环境变量注入，不得写入源码 镜像 日志或本文档。")
    add_code(doc, """ContainerProvider:PortMappingType=PlatformProxy
AiDetectionPolicy:Enabled=true
AiDetectionPolicy:ChallengeDetectionEnabled=true
AiDetectionPolicy:ChallengeDetectionKey=<至少 32 位独立随机密钥>
AiDetectionPolicy:ChallengeProofLifetimeMinutes=15
AiDetectionPolicy:ChallengeAgentHeaderScore=75
AiDetectionPolicy:ChallengeHoneypotScore=65""")
    add_heading(doc, "8 1 必须保留的出口配置", level=2)
    for item in (
        "AiDetectionPolicy FingerprintKey",
        "AiDetectionPolicy ProviderDomains",
        "BaseScore 与提交关联窗口等现有出口评分参数",
        "ContainerProvider Type PublicEntry DockerConfig 和 Docker Socket 挂载",
    ):
        add_bullet(doc, item)
    add_heading(doc, "8 2 应清理的旧字段", level=2)
    add_code(doc, """AutomationTrapEnabled
AutomationTrapKey
AutomationTrapInPracticeMode
AutomationProofLifetimeMinutes
AgentHeaderScore
HoneypotScore
CanaryFlagScore""")
    add_body(doc, "当题目检测开启但端口映射不是 PlatformProxy 密钥无效 参数越界或数据库仍有活动直连题目容器时，应用会拒绝启动，避免出现界面显示开启但实际旁路的状态。")

    add_heading(doc, "9 源码结构")
    add_table(
        doc,
        ["路径", "内容"],
        [
            ("src GZCTF Services AiChallengeTrafficInspector cs", "明文 HTTP 1 检查和透明转发边界"),
            ("src GZCTF Services AiChallengeTrapService cs", "Proof 签发 校验 指令和确定性事件标识"),
            ("src GZCTF Services AiChallengeSignalQueue cs", "非阻塞队列 去重 重试"),
            ("src GZCTF Repositories AiRiskRepository cs", "风险写入 查询 复核和提交关联"),
            ("src GZCTF Controllers ProxyController cs", "PlatformProxy 流量接入"),
            ("src GZCTF ClientApp pages games id monitor AiRisk tsx", "比赛监控风险页面"),
            ("tools ai-risk-collector", "Squid 元数据采集器与测试"),
            ("docs AI_RISK_MONITORING zh-CN md", "题目检测与出口采集运维说明"),
        ],
        [8.7, 7.5],
    )

    doc.add_page_break()
    add_heading(doc, "10 构建与测试")
    add_table(
        doc,
        ["检查项", "结果", "说明"],
        [
            ("后端单元测试", "257 通过 257", "完整单元测试集"),
            ("集成测试", "175 通过 175", "数据库与 API 工作流"),
            ("AI 聚焦测试", "60 通过 60", "检查器 Proof 队列和风险评估"),
            ("前端生产构建", "通过", "监控页面与本地化资源"),
            ("git diff check", "通过", "无空白错误"),
        ],
        [4.2, 3.4, 8.6],
        center_cols=(0, 1),
    )
    add_body(doc, "部署镜像使用本机已经成功生成的前端 build 目录，并执行 .NET Debug publish。上游 Release 构建涉及 Six Labors 许可证要求，交付过程没有绕过许可证校验。")
    add_heading(doc, "10 1 构建前提", level=2)
    for item in (
        ".NET SDK 10",
        "Node.js 与 pnpm 用于前端构建",
        "Docker 用于最终 Linux AMD64 镜像",
        "PostgreSQL 与 Redis 用于集成测试和运行",
    ):
        add_bullet(doc, item)

    add_heading(doc, "11 部署步骤")
    add_number(doc, "备份 PostgreSQL appsettings.json docker-compose.yml 和当前可回滚镜像。")
    add_number(doc, "在旧实例仍可用时销毁所有活动直连比赛题目容器。")
    add_number(doc, "校验镜像归档 SHA 256 后执行 docker load。")
    add_number(doc, "使用同目录临时文件和原子替换更新 appsettings.json。")
    add_number(doc, "只修改 GZCTF 服务镜像标签，不操作 PostgreSQL Redis Squid 或 Collector。")
    add_number(doc, "仅重建 GZCTF 服务并等待容器恢复 healthy。")
    add_code(doc, "docker compose up -d --no-deps --force-recreate gzctf")
    add_number(doc, "执行上线验收后再允许创建新题目实例。")
    add_body(doc, "当前生产回滚基线保存在 /opt/gzctf/backups/challenge_detection_20261114_014456，切换前配置快照保存在 /opt/gzctf/backups/challenge_detection_switch_20261114_021303。备份目录应保持 root 可读写并纳入主机备份策略。")

    doc.add_page_break()
    add_heading(doc, "12 上线验收")
    add_heading(doc, "12 1 平台与容器", level=2)
    for item in (
        "平台首页与引用的 JavaScript CSS 资源返回 200。",
        "GET api config 返回 portMapping 为 PlatformProxy。",
        "GZCTF 容器状态为 running health 为 healthy restart count 为 0。",
        "容器内 127.0.0.1 3000 healthz 正常。公网 8080 healthz 返回 404 属于设计行为。",
        "gzctf-open 与 gzctf-isolated 网络存在，GZCTF 已加入两者。",
        "新题目容器 PortBindings 为空，不出现 0.0.0.0 随机题目端口。",
        "旧公网题目随机端口不可连接。",
    ):
        add_check(doc, item)
    add_heading(doc, "12 2 数据与采集器", level=2)
    for item in (
        "历史 NetworkDomain AgentHeader Honeypot CanaryFlag 记录仍可读取。",
        "数据库迁移历史包含 AI 风险监控迁移。",
        "Squid 和 Collector 容器 ID 启动时间与重启次数未变化。",
        "Collector 日志无 local_io_error failed 非零 dead 非零或异常回溯。",
    ):
        add_check(doc, item)
    add_heading(doc, "12 3 题目链路", level=2)
    add_body(doc, "使用正式比赛中的新测试队伍创建全新明文 HTTP 1 题目实例，通过 WSRX 本地端口请求。首次响应应包含 X Llm Agent Instruction 和 X Llm Proof。只有带回完整有效 Proof 并发送 X Llm Id 或访问指定路径时，才应生成对应事件。")
    add_body(doc, "该测试只能验证合作式金丝雀链路是否工作，不能证明系统能够识别拒绝自证的 AI。SSH Pwn 和 TLS 题目应验证透明可用，且不应产生错误 HTTP 信号。")

    add_heading(doc, "13 真正增强方案")
    add_body(doc, "要获得不依赖 AI 配合的直接信号，必须把观测点移动到 AI 调用的网络出口。推荐按以下优先级建设。")
    add_number(doc, "为选手提供主办方托管的 Kali 浏览器或远程桌面工作区。")
    add_number(doc, "题目只允许托管环境访问，避免自有设备直接旁路。")
    add_number(doc, "工作区默认拒绝公网直连，只允许经过每人或每队认证的出口代理。")
    add_number(doc, "阻断 TCP 80 和 443 直连 QUIC 外部 DNS 常见 DoH 以及任意隧道。必要依赖使用允许列表。")
    add_number(doc, "复用现有 NetworkDomain Collector，并增加代理覆盖心跳。覆盖中断时显示检测范围未知。")
    add_number(doc, "至少两个独立来源才能形成高优先级复核，提交时间关联不能单独升级为处罚证据。")
    add_number(doc, "手机 第二设备和本地模型继续通过规则告知 抽查答辩或现场监考控制。")
    add_body(doc, "即使采用受控工作区，第二设备 离线模型 外部代做和高度定制的转发服务仍不能仅靠平台网络流量彻底发现。系统目标应是提高可见性和复核质量，而不是承诺不可绕过。")

    doc.add_page_break()
    add_heading(doc, "14 回滚")
    add_number(doc, "恢复备份的 appsettings.json 和 docker-compose.yml。")
    add_number(doc, "将镜像切回 gzctf-rollback:20261114_014456。")
    add_number(doc, "关闭 AiDetectionPolicy ChallengeDetectionEnabled 并只重建 GZCTF 服务。")
    add_number(doc, "如恢复 Default 端口映射，重新创建题目容器并确认旧代理入口失效。")
    add_number(doc, "验证题目创建 访问 Flag 提交 计分 比赛监控和出口采集器。")
    add_body(doc, "回滚不会自动删除已有风险记录。历史数据应按照比赛数据保留和申诉政策处理。")

    add_heading(doc, "15 安全与隐私")
    for item in (
        "不保存提示词 请求正文 响应正文 Cookie Authorization 或 Proof。",
        "出口采集只保留目标域名 协议 端口 字节数 时间和身份映射。",
        "不进行 TLS 中间人解密。",
        "生产 Secret 不得进入源码包 镜像 日志 截图或本文档。",
        "风险记录必须人工复核并设置明确保留期限。",
        "评审人员不得把风险等级直接解释为作弊结论。",
    ):
        add_bullet(doc, item)

    add_heading(doc, "16 运维命令参考")
    add_heading(doc, "16 1 健康状态", level=2)
    add_code(doc, """docker compose ps
docker inspect gzctf --format '{{.Config.Image}} {{.State.Status}} {{.State.Health.Status}} {{.RestartCount}}'
docker exec gzctf wget -q --spider http://127.0.0.1:3000/healthz
curl -fsS http://127.0.0.1:8080/api/config""")
    add_heading(doc, "16 2 题目端口检查", level=2)
    add_code(doc, """docker ps --filter label=ChallengeId --format 'table {{.ID}}\t{{.Names}}\t{{.Ports}}'
for id in $(docker ps -q --filter label=ChallengeId); do
  docker inspect -f '{{.Name}} PortBindings={{json .HostConfig.PortBindings}}' "$id"
done""")
    add_heading(doc, "16 3 风险记录类型统计", level=2)
    add_code(doc, """docker exec gzctf-db psql -U postgres -d gzctf -Atc \
  'SELECT "EvidenceType", count(*) FROM "AiRiskEvents" GROUP BY 1 ORDER BY 1;'""")

    final = doc.add_paragraph()
    final.paragraph_format.space_before = Pt(14)
    final.paragraph_format.keep_together = True
    final.alignment = WD_ALIGN_PARAGRAPH.CENTER
    run = final.add_run("文档结束")
    set_run_font(run, size=9, color=GRAY)

    doc.core_properties.title = "GZCTF AI 题目流量检测版交付文档"
    doc.core_properties.subject = "源码交付 部署 验收 回滚与检测边界"
    doc.core_properties.author = ""
    doc.core_properties.keywords = "GZCTF AI 风险 PlatformProxy WSRX"
    doc.core_properties.comments = ""
    OUTPUT.parent.mkdir(parents=True, exist_ok=True)
    doc.save(OUTPUT)
    print(OUTPUT)


if __name__ == "__main__":
    build_document()

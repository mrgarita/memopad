using System.ComponentModel;
using System.Drawing;
using System.Windows.Forms;
using Memopad.Services;

namespace Memopad.Views;

/// <summary>
/// タイトル行に置くボタン（タブの×、＋、最小化／最大化／閉じる）。
/// 見た目は自前で描くが、支援技術に名前と役割が伝わるよう Button を継承している
/// （素の Control は UI Automation から名前の無い Pane にしか見えない）。
/// </summary>
internal sealed class TitleBarButton : Button
{
    private bool _hot;
    private Font? _font;
    private int _fontDpi;

    public TitleBarButton(string glyph, bool useGlyphFont, int fontSize)
    {
        Glyph = glyph;
        UseGlyphFont = useGlyphFont;
        FontSize = fontSize;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.Selectable, false);   // フォーカスは本文に置いたままにする
        TabStop = false;
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        Text = string.Empty;                          // 表示は OnPaint で自前に描く
        AccessibleRole = AccessibleRole.PushButton;
    }

    /// <summary>描く文字（アイコン フォントのグリフ、または「＋」「✕」）。</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string Glyph { get; set; }

    /// <summary>アイコン フォント（Segoe Fluent Icons）で描くか。</summary>
    public bool UseGlyphFont { get; }

    /// <summary>文字の大きさ（論理 px）。</summary>
    public int FontSize { get; }

    /// <summary>閉じるボタンはホバーで赤くする（Windows 11 と同じ）。</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool IsCloseButton { get; init; }

    /// <summary>角丸の半径（論理 px）。0 ならホバーを四角く塗る（キャプション ボタン）。</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int CornerRadius { get; init; } = 4;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public ThemePalette Palette { get; set; } = ThemePalette.Light;

    /// <summary>マウスが載っているか（親のタブが自分の見た目を合わせるために読む）。</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool IsHot => _hot;

    /// <summary>ホバー状態が変わった（タブが×の上でも自分のホバー表示を保つために使う）。</summary>
    public event Action? HotChanged;

    private int S(int v) => (int)Math.Round(v * DeviceDpi / 96.0);

    private Font GlyphFont
    {
        get
        {
            if (_font is null || _fontDpi != DeviceDpi)
            {
                _font?.Dispose();
                _font = UiStyle.PixelFont(UseGlyphFont ? UiStyle.GlyphFontName : UiStyle.UiFontName, S(FontSize));
                _fontDpi = DeviceDpi;
            }
            return _font;
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        var color = Palette.Text;
        if (_hot)
        {
            if (IsCloseButton)
            {
                using var brush = new SolidBrush(Color.FromArgb(0xC4, 0x2B, 0x1C));
                g.FillRectangle(brush, ClientRectangle);
                color = Color.White;
            }
            else if (CornerRadius > 0)
            {
                UiStyle.FillRounded(g, ClientRectangle, S(CornerRadius), Palette.TabHover);
            }
            else
            {
                using var brush = new SolidBrush(Palette.TabHover);
                g.FillRectangle(brush, ClientRectangle);
            }
        }
        TextRenderer.DrawText(g, Glyph, GlyphFont, ClientRectangle, color, UiStyle.CenterFlags);
    }

    protected override void WndProc(ref Message m)
    {
        // ボタンの端がウィンドウの縁に重なるところ（右上隅など）はリサイズを優先する
        if (ChromeHitTest.TryPassToFrame(this, ref m)) return;
        base.WndProc(ref m);
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        _hot = true;
        Invalidate();
        HotChanged?.Invoke();
        base.OnMouseEnter(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hot = false;
        Invalidate();
        HotChanged?.Invoke();
        base.OnMouseLeave(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _font?.Dispose();
        base.Dispose(disposing);
    }
}

/// <summary>
/// タイトル行のタブ 1 つ。選択中とホバーで背景（上だけ角丸）を塗り、表題と閉じるボタンを載せる。
/// 支援技術にはタブ（PageTab）として見える。
/// </summary>
internal sealed class TabButton : Button
{
    private readonly TitleBarButton _close;
    private ThemePalette _palette = ThemePalette.Light;
    private bool _hot;
    private bool _selected;
    private Font? _font;
    private int _fontDpi;
    private Point? _pressedAt;

    public TabButton(DocumentTab tab)
    {
        Tab = tab;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.Selectable, false);   // フォーカスは本文に置いたままにする
        TabStop = false;
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        Text = string.Empty;                          // 表示は OnPaint で自前に描く
        AccessibleRole = AccessibleRole.PageTab;

        _close = new TitleBarButton("✕", useGlyphFont: false, fontSize: 11);
        _close.Click += (_, _) => CloseRequested?.Invoke(Tab);
        _close.HotChanged += Invalidate;   // ×の上でもタブのホバー表示を保つ
        Controls.Add(_close);
        UpdateText();
    }

    public DocumentTab Tab { get; }

    /// <summary>タブがクリックされた。</summary>
    public event Action<DocumentTab>? Selecting;

    /// <summary>×または中クリックで閉じる要求。</summary>
    public event Action<DocumentTab>? CloseRequested;

    /// <summary>左ボタンを押したまま動かした（引数は、押した位置＝タブ内の座標と、今のマウスの位置＝画面の座標）。</summary>
    public event Action<TabButton, Point, Point>? Dragging;

    /// <summary>ドラッグが終わった（ボタンを放した、またはマウスを受け取れなくなった）。</summary>
    public event Action<TabButton>? DragEnded;

    /// <summary>ボタンを押したままでも、これ以上 <see cref="Dragging"/> を上げない（別ウィンドウへの切り離しを始めたとき）。</summary>
    public void StopDragging() => _pressedAt = null;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Selected
    {
        get => _selected;
        set { if (_selected != value) { _selected = value; Invalidate(); } }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public ThemePalette Palette
    {
        get => _palette;
        set { _palette = value; _close.Palette = value; Invalidate(); }
    }

    /// <summary>表題（未保存の●を含む）とツールチップ用の名前を最新にする。</summary>
    public void UpdateText()
    {
        AccessibleName = Tab.Document.TabTitle;
        _close.AccessibleName = $"{Tab.Document.Title} を閉じる";
        Invalidate();
    }

    /// <summary>表題を収めるのに必要な幅。</summary>
    public int PreferredWidth =>
        TextRenderer.MeasureText(Tab.Document.TabTitle, TextFont, new Size(int.MaxValue, Math.Max(1, Height)), UiStyle.TabTextFlags).Width
        + S(12) + S(8) + S(22) + S(4);

    private int S(int v) => (int)Math.Round(v * DeviceDpi / 96.0);

    private Font TextFont
    {
        get
        {
            if (_font is null || _fontDpi != DeviceDpi)
            {
                _font?.Dispose();
                _font = UiStyle.PixelFont(UiStyle.UiFontName, S(13));
                _fontDpi = DeviceDpi;
            }
            return _font;
        }
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        var size = S(22);
        _close.SetBounds(Width - S(4) - size, (Height - size) / 2, size, size);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        // タブの外（角丸の外側）はタイトル行の色で塗る
        g.Clear(_palette.TitleBar);
        var hot = _hot || _close.IsHot;
        var fill = _selected ? _palette.MenuBar : hot ? _palette.TabHover : _palette.TitleBar;
        if (_selected || hot) UiStyle.FillRounded(g, ClientRectangle, S(6), fill, topOnly: true);
        _close.BackColor = fill;

        var textRect = new Rectangle(S(12), 0, Math.Max(0, Width - S(12) - S(8) - S(22) - S(4)), Height);
        TextRenderer.DrawText(g, Tab.Document.TabTitle, TextFont, textRect, _palette.Text, UiStyle.TabTextFlags);
    }

    protected override void WndProc(ref Message m)
    {
        if (ChromeHitTest.TryPassToFrame(this, ref m)) return;
        base.WndProc(ref m);
    }

    protected override void OnMouseEnter(EventArgs e) { _hot = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hot = false; Invalidate(); base.OnMouseLeave(e); }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        // 押した時点で切り替える（メモ帳やブラウザと同じ操作感）
        if (e.Button == MouseButtons.Left)
        {
            _pressedAt = e.Location;
            Selecting?.Invoke(Tab);
        }
        base.OnMouseDown(e);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left && _pressedAt is { } grab) Dragging?.Invoke(this, grab, PointToScreen(e.Location));
        base.OnMouseMove(e);
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        // ボタンを放したときも、途中でマウスを取り上げられたとき（別のウィンドウが前面に出たなど）もここを通る
        base.OnMouseCaptureChanged(e);
        if (Capture) return;
        _pressedAt = null;
        DragEnded?.Invoke(this);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        // 放す直前の移動が届いていないことがある（遠隔操作ソフトなどがマウスの位置を直接動かした場合）ので、放した位置でも見る
        if (e.Button == MouseButtons.Left && _pressedAt is { } grab) Dragging?.Invoke(this, grab, PointToScreen(e.Location));
        // 中クリックでタブを閉じる（ブラウザと同じ操作感）
        if (e.Button == MouseButtons.Middle && ClientRectangle.Contains(e.Location)) CloseRequested?.Invoke(Tab);
        base.OnMouseUp(e);
    }

    protected override AccessibleObject CreateAccessibilityInstance() => new TabAccessibleObject(this);

    private sealed class TabAccessibleObject(TabButton owner) : ButtonBaseAccessibleObject(owner)
    {
        public override AccessibleStates State =>
            owner.Selected ? base.State | AccessibleStates.Selected : base.State;

        public override string DefaultAction => "選択";

        public override void DoDefaultAction() => owner.Selecting?.Invoke(owner.Tab);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _font?.Dispose();
        base.Dispose(disposing);
    }
}

/// <summary>
/// 自前のタイトル行。左からアプリ アイコン、タブ、＋ボタン、右端に最小化／最大化／閉じるボタンを並べる
/// （メモ帳と同じくタブをタイトル行に載せる。v0.8.0 で WPF の WindowChrome から Windows Forms に置き換え）。
///
/// タブやボタンは実体のあるコントロールなので、支援技術から名前と位置が見え、クリックもそのまま届く。
/// 何も無いところは <see cref="ChromeHitTest"/> で当たり判定を親フォームへ譲り、親が HTCAPTION と
/// 答える。これでドラッグ移動・ダブルクリックでの最大化・右クリックのシステム メニューは
/// Windows がそのまま面倒を見る（v0.8.0 では譲っていなかったため移動も最大化もできなかった）。
/// </summary>
public sealed class TitleBar : Control
{
    private readonly List<TabButton> _tabButtons = new();
    private readonly TitleBarButton _newTabButton;
    private readonly TitleBarButton _minimizeButton;
    private readonly TitleBarButton _maximizeButton;
    private readonly TitleBarButton _closeButton;
    private readonly ToolTip _tip = new() { InitialDelay = 700, ReshowDelay = 500, AutoPopDelay = 5000 };
    private ThemePalette _palette = ThemePalette.Light;
    private Icon? _appIcon;
    private bool _maximized;

    // タブのドラッグ（並べ替え・切り離し）。動かしていないときは _dragButton が null
    private TabButton? _dragButton;
    private int _dragLeft;         // 動かしているタブの左端（マウスに付いていく）
    private int _dragStartIndex;   // 動かし始めたときの順番（Esc で戻す先）

    public TitleBar()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.Selectable, false);
        TabStop = false;
        AccessibleRole = AccessibleRole.ToolBar;

        _newTabButton = new TitleBarButton("＋", useGlyphFont: false, fontSize: 15) { AccessibleName = "新しいタブ" };
        _newTabButton.Click += (_, _) => NewTabRequested?.Invoke();
        _minimizeButton = new TitleBarButton(UiStyle.GlyphMinimize, useGlyphFont: true, fontSize: 10) { CornerRadius = 0, AccessibleName = "最小化" };
        _minimizeButton.Click += (_, _) => MinimizeRequested?.Invoke();
        _maximizeButton = new TitleBarButton(UiStyle.GlyphMaximize, useGlyphFont: true, fontSize: 10) { CornerRadius = 0, AccessibleName = "最大化" };
        _maximizeButton.Click += (_, _) => MaximizeRequested?.Invoke();
        _closeButton = new TitleBarButton(UiStyle.GlyphClose, useGlyphFont: true, fontSize: 10) { CornerRadius = 0, IsCloseButton = true, AccessibleName = "閉じる" };
        _closeButton.Click += (_, _) => CloseRequested?.Invoke();

        Controls.AddRange(new Control[] { _newTabButton, _minimizeButton, _maximizeButton, _closeButton });
        _tip.SetToolTip(_newTabButton, "新しいタブ (Ctrl+N)");
        _tip.SetToolTip(_minimizeButton, "最小化");
        _tip.SetToolTip(_maximizeButton, "最大化");
        _tip.SetToolTip(_closeButton, "閉じる");
    }

    /// <summary>タブがクリックされた。</summary>
    public event Action<DocumentTab>? TabSelected;

    /// <summary>タブの×（または中クリック）で閉じる要求。</summary>
    public event Action<DocumentTab>? TabCloseRequested;

    /// <summary>ドラッグでタブの順番が変わった（引数はタブと新しい順番）。</summary>
    public event Action<DocumentTab, int>? TabReordered;

    /// <summary>
    /// タブが並びの外へ引き出された（引数はタブと、つかんだ位置＝タブ内の座標）。
    /// タブが 1 つしか無いウィンドウでは、動かし始めた時点で上げる（ウィンドウごと動かす）。
    /// </summary>
    public event Action<DocumentTab, Point>? TabDraggedOut;

    public event Action? NewTabRequested;
    public event Action? MinimizeRequested;
    public event Action? MaximizeRequested;
    public event Action? CloseRequested;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public ThemePalette Palette
    {
        get => _palette;
        set
        {
            _palette = value;
            BackColor = value.TitleBar;
            foreach (var b in Controls.OfType<TitleBarButton>()) { b.Palette = value; b.BackColor = value.TitleBar; }
            foreach (var t in _tabButtons) t.Palette = value;
            Invalidate(true);
        }
    }

    /// <summary>左端に出すアプリ アイコン（16 px）。</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Icon? AppIcon
    {
        get => _appIcon;
        set { _appIcon = value; Invalidate(); }
    }

    /// <summary>最大化中は「元に戻す」のグリフにする。</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool IsMaximized
    {
        get => _maximized;
        set
        {
            if (_maximized == value) return;
            _maximized = value;
            _maximizeButton.Glyph = value ? UiStyle.GlyphRestore : UiStyle.GlyphMaximize;
            _maximizeButton.AccessibleName = value ? "元に戻す" : "最大化";
            _tip.SetToolTip(_maximizeButton, _maximizeButton.AccessibleName);
            _maximizeButton.Invalidate();
        }
    }

    /// <summary>指定した位置（このコントロール内の座標）にタブやボタンがあるか。親のヒット テストが使う。</summary>
    public bool HasInteractiveChildAt(Point point) => GetChildAtPoint(point) is not null;

    protected override void WndProc(ref Message m)
    {
        // タブやボタンが無いところは、移動とリサイズの判定を親フォームへ譲る
        if (ChromeHitTest.TryPassToFrame(this, ref m)) return;
        base.WndProc(ref m);
    }

    /// <summary>タブの一覧と選択中のタブを反映する。</summary>
    public void SetTabs(IReadOnlyList<DocumentTab> tabs, DocumentTab? selected)
    {
        var order = tabs.ToList();
        // 無くなったタブのコントロールを外す
        for (var i = _tabButtons.Count - 1; i >= 0; i--)
        {
            if (tabs.Contains(_tabButtons[i].Tab)) continue;
            var old = _tabButtons[i];
            if (old == _dragButton) _dragButton = null;
            _tabButtons.RemoveAt(i);
            Controls.Remove(old);
            old.Dispose();
        }
        // 増えたタブのコントロールを作る
        foreach (var tab in tabs)
        {
            if (_tabButtons.Any(b => b.Tab == tab)) continue;
            var button = new TabButton(tab) { Palette = _palette };
            button.Selecting += t => TabSelected?.Invoke(t);
            button.CloseRequested += t => TabCloseRequested?.Invoke(t);
            button.Dragging += OnTabDragging;
            button.DragEnded += OnTabDragEnded;
            _tabButtons.Add(button);
            Controls.Add(button);
        }
        _tabButtons.Sort((a, b) => order.IndexOf(a.Tab).CompareTo(order.IndexOf(b.Tab)));
        foreach (var button in _tabButtons)
        {
            button.Selected = button.Tab == selected;
            _tip.SetToolTip(button, button.Tab.Document.FilePath);
        }
        LayoutTabs();
    }

    /// <summary>タブの表題（未保存の●など）が変わったときに描き直す。</summary>
    public void RefreshTabs()
    {
        foreach (var button in _tabButtons)
        {
            button.UpdateText();
            _tip.SetToolTip(button, button.Tab.Document.FilePath);
        }
        LayoutTabs();
    }

    // =====================================================================
    // タブのドラッグ：並びの中なら並べ替え、外へ引き出したら別ウィンドウ（v0.11.0。FB-33）
    // =====================================================================

    /// <summary>タブを動かしている最中か（Esc で取りやめるかの判定に使う）。</summary>
    public bool IsDraggingTab => _dragButton is not null;

    /// <summary>タブの位置（このコントロール内の座標）。</summary>
    public Rectangle GetTabBounds(DocumentTab tab) =>
        _tabButtons.FirstOrDefault(b => b.Tab == tab)?.Bounds ?? Rectangle.Empty;

    /// <summary>左端を <paramref name="left"/>（このコントロール内の x 座標）に置いたタブが、左から何番目に入るか。</summary>
    public int GetDropIndex(int left) => IndexAt(left, except: null);

    /// <summary>ほかのウィンドウから運ばれてきたタブを、左端が <paramref name="left"/> に来るように置き、順番も合わせる。</summary>
    public void DragTabTo(DocumentTab tab, int left)
    {
        if (_tabButtons.FirstOrDefault(b => b.Tab == tab) is not { } button) return;
        if (_dragButton != button) BeginTabDrag(button);
        FollowMouse(left);
    }

    /// <summary>運んでいたタブを、決まった順番の位置に収める。</summary>
    public void EndTabDrag()
    {
        _dragButton = null;
        LayoutTabs();
    }

    /// <summary>動かしている途中のタブを元の順番に戻す（Esc）。</summary>
    public void CancelTabDrag()
    {
        if (_dragButton is not { } button) return;
        var index = _dragStartIndex;
        button.StopDragging();
        EndTabDrag();
        TabReordered?.Invoke(button.Tab, index);
    }

    private void OnTabDragging(TabButton button, Point grab, Point screen)
    {
        var p = PointToClient(screen);
        if (_dragButton is null)
        {
            // クリックのときのわずかな手ぶれでは動かさない
            var moved = new Size(p.X - button.Left - grab.X, p.Y - button.Top - grab.Y);
            if (Math.Abs(moved.Width) < S(5) && Math.Abs(moved.Height) < S(5)) return;
            _tip.Hide(button);   // ファイルのパスの吹き出しが出たまま残らないようにする
            if (_tabButtons.Count == 1)
            {
                // 並べ替える相手がいないので、ウィンドウごと動かす
                button.StopDragging();
                TabDraggedOut?.Invoke(button.Tab, grab);
                return;
            }
            BeginTabDrag(button);
        }

        // タイトル行から少し離れるまでは並べ替えとして扱う（横に動かすときの上下のぶれを許す）
        if (!IsNearTabs(screen))
        {
            button.StopDragging();
            EndTabDrag();
            TabDraggedOut?.Invoke(button.Tab, grab);
            return;
        }
        FollowMouse(p.X - grab.X);
    }

    private void OnTabDragEnded(TabButton button)
    {
        if (_dragButton == button) EndTabDrag();
    }

    /// <summary>画面上の位置が、タイトル行かそのすぐ近く（24 px 以内）にあるか。</summary>
    public bool IsNearTabs(Point screen)
    {
        var strip = ClientRectangle;
        strip.Inflate(S(24), S(24));
        return strip.Contains(PointToClient(screen));
    }

    private void BeginTabDrag(TabButton button)
    {
        _dragButton = button;
        _dragStartIndex = _tabButtons.IndexOf(button);
        button.BringToFront();
    }

    /// <summary>動かしているタブの左端を <paramref name="left"/> に置き、ほかのタブの中央を越えたら順番を入れ替える。</summary>
    private void FollowMouse(int left)
    {
        if (_dragButton is not { } button) return;
        _dragLeft = left;
        var index = IndexAt(left, except: button);
        if (index != _tabButtons.IndexOf(button)) TabReordered?.Invoke(button.Tab, index);
        LayoutTabs();
    }

    /// <summary>
    /// 左から何番目に入るか。<paramref name="except"/>（動かしているタブ）を除いて詰めて並べたとき、中央が
    /// <paramref name="x"/> より左にあるタブを数える。今の並び順によらないので、幅の違うタブを入れ替えても
    /// 行ったり来たりしない。
    /// </summary>
    private int IndexAt(int x, TabButton? except)
    {
        var index = 0;
        var left = TabsLeft;
        foreach (var b in _tabButtons)
        {
            if (b == except) continue;
            left += S(TabGap);
            if (left + b.Width / 2 >= x) break;
            left += b.Width;
            index++;
        }
        return index;
    }

    private int S(int v) => (int)Math.Round(v * DeviceDpi / 96.0);

    /// <summary>タブどうしのすき間（論理 px）。</summary>
    private const int TabGap = 4;

    /// <summary>タブを並べ始める位置（アプリ アイコンの右）。</summary>
    private int TabsLeft => S(12) + S(16) + S(4);

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        LayoutTabs();
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        LayoutTabs();
    }

    /// <summary>タブとボタンを並べる。タブは表題に合わせ（120〜240 px）、入り切らないときは均等に縮める（最小 60 px）。</summary>
    private void LayoutTabs()
    {
        if (Width <= 0 || Height <= 0) return;
        var capW = S(46);
        var capH = S(30);
        var right = Width;
        _closeButton.SetBounds(right - capW, 0, capW, capH);
        _maximizeButton.SetBounds(right - capW * 2, 0, capW, capH);
        _minimizeButton.SetBounds(right - capW * 3, 0, capW, capH);

        var tabH = S(34);
        var tabTop = Height - tabH;
        var gap = S(TabGap);
        var plusW = S(30);
        var plusH = S(28);
        var x = TabsLeft;
        var avail = right - capW * 3 - x - (gap + plusW) - S(8);

        var widths = new int[_tabButtons.Count];
        var total = 0;
        for (var i = 0; i < _tabButtons.Count; i++)
        {
            _tabButtons[i].Height = tabH;   // PreferredWidth は Height を使うので先に決める
            widths[i] = Math.Clamp(_tabButtons[i].PreferredWidth, S(120), S(240));
            total += widths[i] + gap;
        }
        if (total > avail && _tabButtons.Count > 0)
        {
            // 均等に縮めて収める（メモ帳もタブが増えると幅を詰める）
            var each = Math.Max(S(60), avail / _tabButtons.Count - gap);
            for (var i = 0; i < widths.Length; i++) widths[i] = Math.Min(widths[i], each);
        }

        for (var i = 0; i < _tabButtons.Count; i++)
        {
            x += gap;
            // 動かしている途中のタブの場所は空けておき、タブ自体はあとでマウスの位置に置く
            if (_tabButtons[i] != _dragButton) _tabButtons[i].SetBounds(x, tabTop, widths[i], tabH);
            x += widths[i];
        }
        if (_dragButton is not null)
        {
            var width = widths[_tabButtons.IndexOf(_dragButton)];
            var first = TabsLeft + gap;
            _dragButton.SetBounds(Math.Clamp(_dragLeft, first, Math.Max(first, x - width)), tabTop, width, tabH);
        }
        _newTabButton.SetBounds(x + gap, tabTop + (tabH - plusH) / 2, plusW, plusH);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(_palette.TitleBar);
        if (_appIcon is not null)
        {
            var size = S(16);
            g.DrawIcon(_appIcon, new Rectangle(S(12), (Height - size) / 2, size, size));
        }
        base.OnPaint(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _tip.Dispose();
        base.Dispose(disposing);
    }
}

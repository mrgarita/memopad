using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Memopad.Services;

namespace Memopad.Views;

/// <summary>
/// メイン ウィンドウ：タブのドラッグ（並べ替え・別ウィンドウへの切り離し・ほかのウィンドウへの移動。v0.11.0。FB-33）。
///
/// タブを並びの外へ引き出すと、その場で新しいウィンドウを作ってタブを移し、Windows 標準の「ウィンドウの移動」を
/// そのまま始める。マウスのボタンは押したままなので、引き出したウィンドウがマウスに付いてくる。移動は Windows が
/// 面倒を見るので、画面の端へのスナップも普通のウィンドウと同じように効く。
///
/// 新しいウィンドウは同じプロセスの中に作る（「新しいウィンドウ」メニューは別プロセス）。エディタの HWND を
/// 親だけ付け替えて移せるので、元に戻す履歴・カーソル・未保存の印が残り、大きなファイルも読み直さない。
/// </summary>
public sealed partial class MainForm
{
    private const int WM_SYSCOMMAND = 0x0112;
    private const int SC_MOVE = 0xF010;
    private const uint GW_HWNDNEXT = 2;
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TRANSPARENT = 0x20;
    private const int DWMWA_CLOAKED = 14;

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern int GetMessagePos();

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessageW(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern IntPtr GetTopWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hWnd, uint command);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsWindowEnabled(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);

    [DllImport("user32.dll")]
    private static extern int GetWindowLongW(IntPtr hWnd, int index);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hWnd, int attribute, out int value, int size);

    /// <summary>タブをつかんでウィンドウを動かしている最中か（タイトル行の空きをつかんだ普通の移動では false）。</summary>
    private bool _movingByTab;

    /// <summary>動かしているタブと、つかんだ位置（タブ内の座標）。</summary>
    private DocumentTab? _movingTab;
    private Point _grab;

    /// <summary>移動先を自分で合わせるか（<see cref="AlignMoveToTab"/>）。</summary>
    private bool _alignMove;

    /// <summary>動かしているタブが入っている、ほかのウィンドウ（重なっている間だけ。無ければ null）。</summary>
    private MainForm? _dockedIn;

    /// <summary><see cref="_dockedIn"/> が、タブを受け取る前に選んでいたタブ。</summary>
    private DocumentTab? _selectedBeforeDock;

    /// <summary>タブをほかのウィンドウへ渡して空になり、閉じるところか。</summary>
    private bool _gaveTabAway;

    /// <summary>このプロセスで開いているメイン ウィンドウ（切り離したものを含む）。</summary>
    private static IReadOnlyList<MainForm> OpenWindows => Application.OpenForms.OfType<MainForm>().ToList();

    /// <summary>タブの順番を変える。</summary>
    private void MoveTab(DocumentTab tab, int index)
    {
        _tabs.Remove(tab);
        _tabs.Insert(Math.Clamp(index, 0, _tabs.Count), tab);
        _titleBar.SetTabs(_tabs, _current);
    }

    /// <summary>タブが並びの外へ引き出された。<paramref name="grab"/> はつかんだ位置（タブ内の座標）。</summary>
    private void OnTabDraggedOut(DocumentTab tab, Point grab)
    {
        // いまはタブのマウス処理の中なので、抜けてからタブを外す
        BeginInvoke(() =>
        {
            if (!_tabs.Contains(tab)) return;
            if (_tabs.Count == 1) MoveByTab(grab, returnTo: null, returnIndex: 0);
            else TearOffTab(tab, grab);
        });
    }

    /// <summary>タブを新しいウィンドウに移し、マウスに付けて動かす。</summary>
    private void TearOffTab(DocumentTab tab, Point grab)
    {
        var index = _tabs.IndexOf(tab);
        // 最大化していても、切り離すほうは元に戻したときの大きさにする
        var size = WindowState == FormWindowState.Normal ? Size : RestoreBounds.Size;
        var window = new MainForm { StartPosition = FormStartPosition.Manual };
        // タブを渡す前に入れ物の HWND を作っておく（エディタの HWND の親を付け替えるだけで済むように）
        _ = window._editorHost.Handle;
        window.Size = new Size(size.Width * window.DeviceDpi / DeviceDpi, size.Height * window.DeviceDpi / DeviceDpi);
        window._zoomPercent = _zoomPercent;
        window._statusBar.ZoomText = $"{_zoomPercent}%";

        DetachTab(tab);
        window.AttachTab(tab, 0);
        window.SelectTab(tab);
        // 残ったタブを選ぶ。ふだんの SelectTab はフォーカスを後回しで移すが、それだと新しいウィンドウを出したあとに
        // このウィンドウが前面に戻ってしまう。出す前の今のうちに移しておく（ここで移しておかないと、次にこの
        // ウィンドウを前面に出したとき、フォーカスの行き先が無くて文字が打てない）
        SelectTab(_tabs[Math.Min(index, _tabs.Count - 1)], focus: false);
        _current?.Editor.FocusEditor();

        window.Location = window.GetLocationUnderCursor(tab, grab);
        window.Show();
        window.Update();
        window.MoveByTab(grab, returnTo: this, returnIndex: index);
    }

    /// <summary>
    /// タブのつかんだ場所がマウスの真下に来る、ウィンドウの位置。
    /// マウスの位置は、Windows の移動処理が起点にするのと同じ「最後に受け取ったメッセージの時点の位置」で見る。
    /// 今の位置（Cursor.Position）で合わせると、処理待ちの間にマウスが進んだ分だけウィンドウが先へずれる。
    /// </summary>
    private Point GetLocationUnderCursor(DocumentTab tab, Point grab)
    {
        var bounds = _titleBar.GetTabBounds(tab);
        var pos = GetMessagePos();
        var cursor = new Point((short)(pos & 0xFFFF), (short)(pos >> 16));
        // 移った先でタブの幅が狭くなっても、×の上には来ないようにする
        return new Point(cursor.X - bounds.X - Math.Min(grab.X, bounds.Width * 3 / 4), cursor.Y - bounds.Y - grab.Y);
    }

    /// <summary>
    /// マウスのボタンが押されたままの状態で、ウィンドウの移動を始める。放すまで戻らない。
    /// 動かしている間にほかの MemoPad のタブの並びに重なると、タブがそちらに入る（<see cref="DockOrUndock"/>）。
    /// Esc で取りやめたら、<paramref name="returnTo"/>（切り離す前のウィンドウ）の元の順番へ戻す。
    /// </summary>
    private void MoveByTab(Point grab, MainForm? returnTo, int returnIndex)
    {
        var tab = _tabs[0];
        var original = Location;
        // 並べた状態と最大化は、動き始めに Windows が元の大きさに戻し、Esc なら元の状態に返す。今は動かさない
        _alignMove = WindowState != FormWindowState.Normal || IsArranged();
        // ドラッグと判定するまでにマウスが進んだ分を追いつかせる
        if (!_alignMove) Location = GetLocationUnderCursor(tab, grab);
        // 引き出してすぐ放していたら、動かさずその場に置く
        if ((MouseButtons & MouseButtons.Left) == 0) return;

        _movingByTab = true;
        _movingTab = tab;
        _grab = grab;
        ReleaseCapture();
        // SC_MOVE に HTCAPTION を足すと、タイトル バーをつかんだのと同じ移動が始まる
        SendMessageW(Handle, WM_SYSCOMMAND, SC_MOVE | HTCAPTION, GetMessagePos());
        _movingByTab = false;
        _movingTab = null;
        if (IsDisposed) return;

        var docked = _dockedIn;
        _dockedIn = null;
        docked?._titleBar.EndTabDrag();
        // ボタンを放さずに移動が終わったら、Esc で取りやめたということ
        if ((MouseButtons & MouseButtons.Left) != 0)
        {
            if (docked is not null) Undock(docked, tab);
            if (returnTo is not { IsDisposed: false })
            {
                // Windows が戻すのは移動を始めた位置なので、その前に合わせた分も含めて元の場所に戻す
                if (!_alignMove) Location = original;
                return;
            }
            GiveTab(tab, returnTo, returnIndex);
            docked = returnTo;
        }
        if (docked is null) return;

        // タブはもう移った先にある。空になったこのウィンドウは閉じる
        docked.Activate();
        docked.SelectTab(tab);
        _gaveTabAway = true;
        Close();
    }

    /// <summary>
    /// 並べた（スナップした）状態や最大化からつかんだときに、これから動く先（WM_MOVING の四角）をマウスに合わせる。
    /// 元の大きさに戻すのは Windows だが、戻すまでにマウスが進んだ分だけ、つかんだ位置がずれたままになるため。
    /// 先に自分で元の大きさへ戻すとずれないが、Esc で取りやめたときに並べた状態へ戻れなくなる。
    /// </summary>
    private void AlignMoveToTab(IntPtr movingRect)
    {
        if (!_alignMove || _movingTab is not { } tab || !_tabs.Contains(tab)) return;
        var rc = Marshal.PtrToStructure<RECT>(movingRect);
        var location = GetLocationUnderCursor(tab, _grab);
        rc = new RECT
        {
            Left = location.X, Top = location.Y,
            Right = location.X + rc.Right - rc.Left, Bottom = location.Y + rc.Bottom - rc.Top,
        };
        Marshal.StructureToPtr(rc, movingRect, false);
    }

    /// <summary>
    /// タブをつかんで動かしているウィンドウが、ほかのウィンドウのタブの並びに重なったら、タブをそちらへ入れて
    /// 自分は見えなくする。離れたら引き取って、また別ウィンドウに戻す。移動そのものは続いているので、
    /// 見えない間もマウスに付いていき、放すまで何度でも出し入れできる。
    /// </summary>
    private void DockOrUndock(Point cursor)
    {
        if (_movingTab is not { } tab) return;
        if (_dockedIn is { } docked && !docked._titleBar.IsNearTabs(cursor))
        {
            docked._titleBar.EndTabDrag();
            _dockedIn = null;
            Undock(docked, tab);
        }
        if (_dockedIn is null)
        {
            if (FindTabStripAt(cursor) is not { } target) return;
            _dockedIn = target;
            _selectedBeforeDock = target._current;
            GiveTab(tab, target, target._titleBar.GetDropIndex(target._titleBar.PointToClient(cursor).X - _grab.X));
            Opacity = 0;
        }
        _dockedIn._titleBar.DragTabTo(tab, _dockedIn._titleBar.PointToClient(cursor).X - _grab.X);
    }

    /// <summary>入れていたタブを引き取り、移った先は入れる前に選んでいたタブに戻す。</summary>
    private void Undock(MainForm docked, DocumentTab tab)
    {
        docked.GiveTab(tab, this, 0);
        docked.SelectTab(_selectedBeforeDock, focus: false);
        Opacity = 1;
    }

    /// <summary>タブをほかのウィンドウへ渡す。フォーカスは移さない（ウィンドウを動かしている途中に呼ぶため）。</summary>
    private void GiveTab(DocumentTab tab, MainForm target, int index)
    {
        DetachTab(tab);
        if (_current == tab) _current = null;
        target.AttachTab(tab, Math.Clamp(index, 0, target._tabs.Count));
        target.SelectTab(tab, focus: false);
    }

    /// <summary>
    /// 画面上の位置にタブの並びがある、このプロセスのほかのウィンドウを返す。手前に別のウィンドウが
    /// 重なっていて見えないときは対象にしない。
    /// </summary>
    private MainForm? FindTabStripAt(Point screen)
    {
        // 手前から順に見て、その位置にある最初のウィンドウ（動かしている自分を除く）で決まる
        for (var h = GetTopWindow(IntPtr.Zero); h != IntPtr.Zero; h = GetWindow(h, GW_HWNDNEXT))
        {
            if (h == Handle || !IsWindowVisible(h) || !GetWindowRect(h, out var r)) continue;
            if (screen.X < r.Left || screen.X >= r.Right || screen.Y < r.Top || screen.Y >= r.Bottom) continue;
            // 見えないもの（別の仮想デスクトップや休止中のアプリ）と、クリックを素通しする飾りは数えない
            if (DwmGetWindowAttribute(h, DWMWA_CLOAKED, out var cloaked, sizeof(int)) == 0 && cloaked != 0) continue;
            if ((GetWindowLongW(h, GWL_EXSTYLE) & WS_EX_TRANSPARENT) != 0) continue;
            // ダイアログを開いているウィンドウ（操作できない）には落とせない
            if (FromHandle(h) is not MainForm window || !IsWindowEnabled(h)) return null;
            return window._titleBar.ClientRectangle.Contains(window._titleBar.PointToClient(screen)) ? window : null;
        }
        return null;
    }
}

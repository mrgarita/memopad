<#
.SYNOPSIS
  タブのドラッグの確認（並べ替え・別ウィンドウへの切り離し・ほかのウィンドウへの移動。FB-33）。

.DESCRIPTION
  MemoPad を起動し、本物のマウス操作でタブを動かして結果を確かめる。

  マウスとキーボードを実際に動かすので、ほかの作業をじゃましないよう次のようにしている。
    - 始める前に、入力が -IdleSeconds 秒とぎれるのを待つ（既定 20 秒。-WaitMinutes 分待ってもだめなら終わる）
    - 途中でマウスが動かされたら、ボタンを放して中断する
    - 設定ファイル（%APPDATA%\MemoPad\settings.json）は退避し、終わったら戻す
    - 自分で起動した MemoPad（PID）だけを扱う
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string]$ExePath,
    [string]$WorkDir = (Join-Path $env:TEMP 'memopad-tabdrag'),
    [string]$ShotDir = '',
    [int]$IdleSeconds = 20,
    [int]$WaitMinutes = 10
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms, System.Drawing, UIAutomationClient, UIAutomationTypes
Add-Type -ReferencedAssemblies System.Drawing @"
using System; using System.Collections.Generic; using System.Drawing; using System.Runtime.InteropServices; using System.Text;
public static class TD {
  [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
  [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
  [StructLayout(LayoutKind.Sequential)] struct LASTINPUTINFO { public uint cbSize; public uint dwTime; }
  delegate bool EnumProc(IntPtr h, IntPtr l);
  [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr c);
  [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LASTINPUTINFO i);
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
  [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
  [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
  [DllImport("user32.dll")] public static extern bool MoveWindow(IntPtr h, int x, int y, int w, int hgt, bool r);
  [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int c);
  [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
  [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT p);
  [DllImport("user32.dll")] public static extern void mouse_event(uint flags, uint dx, uint dy, uint data, UIntPtr extra);
  [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetWindowTextW(IntPtr h, StringBuilder sb, int n);
  [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc cb, IntPtr l);
  [DllImport("user32.dll")] public static extern bool PostMessageW(IntPtr h, uint m, IntPtr w, IntPtr l);
  [DllImport("user32.dll")] public static extern IntPtr SendMessageW(IntPtr h, uint m, IntPtr w, IntPtr l);
  [DllImport("imm32.dll")] public static extern IntPtr ImmGetDefaultIMEWnd(IntPtr h);
  public static double IdleMs() { var i = new LASTINPUTINFO { cbSize = 8 }; GetLastInputInfo(ref i); return unchecked((uint)Environment.TickCount - i.dwTime); }
  public static string Text(IntPtr h) { var sb = new StringBuilder(512); GetWindowTextW(h, sb, 512); return sb.ToString(); }
  public static IntPtr[] Windows(uint pid) {
    var l = new List<IntPtr>();
    EnumWindows((h, p) => { uint q; GetWindowThreadProcessId(h, out q); if (q == pid && IsWindowVisible(h) && Text(h).EndsWith("MemoPad")) l.Add(h); return true; }, IntPtr.Zero);
    return l.ToArray();
  }
  [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr p, EnumProc cb, IntPtr l);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetClassNameW(IntPtr h, StringBuilder sb, int n);
  public static IntPtr Editor(IntPtr w) {   // 見えている本文（Scintilla）
    var e = IntPtr.Zero;
    EnumChildWindows(w, (h, p) => { var sb = new StringBuilder(256); GetClassNameW(h, sb, 256); if (sb.ToString().IndexOf("Scintilla", StringComparison.OrdinalIgnoreCase) >= 0 && IsWindowVisible(h)) { e = h; return false; } return true; }, IntPtr.Zero);
    return e;
  }
  [DllImport("user32.dll")] public static extern bool IsWindowArranged(IntPtr h);
  public static string Pixel(int x, int y) { using (var b = new Bitmap(1, 1)) { using (var g = Graphics.FromImage(b)) g.CopyFromScreen(x, y, 0, 0, new Size(1, 1)); var c = b.GetPixel(0, 0); return c.R.ToString("X2") + c.G.ToString("X2") + c.B.ToString("X2"); } }
  public static void Shot(string path, int x, int y, int w, int h) { using (var b = new Bitmap(w, h)) { using (var g = Graphics.FromImage(b)) g.CopyFromScreen(x, y, 0, 0, new Size(w, h)); b.Save(path); } }
}
"@
[TD]::SetProcessDpiAwarenessContext([IntPtr](-4)) | Out-Null
$AE = [System.Windows.Automation.AutomationElement]; $TS = [System.Windows.Automation.TreeScope]; $CT = [System.Windows.Automation.ControlType]
$tabCond = New-Object System.Windows.Automation.PropertyCondition($AE::ControlTypeProperty, $CT::TabItem)

$script:ok = 0; $script:ng = 0; $script:down = $false
function Check($name, $cond, $detail) {
    if ($cond) { Write-Output ("  OK  {0}  {1}" -f $name, $detail); $script:ok++ } else { Write-Output ("  NG  {0}  {1}" -f $name, $detail); $script:ng++ }
}
function Wait-Idle {
    $limit = (Get-Date).AddMinutes($WaitMinutes)
    while ([TD]::IdleMs() -lt $IdleSeconds * 1000) {
        if ((Get-Date) -gt $limit) { throw "入力が $IdleSeconds 秒とぎれなかったので、始めずに終わります" }
        Start-Sleep -Milliseconds 500
    }
}

# --- マウス。動かす前に、前回置いた場所にあるかを確かめる（人が触ったら中断する）
$script:mx = -1; $script:my = -1
function Assert-Mouse {
    if ($script:mx -lt 0) { return }
    $p = New-Object TD+POINT; [TD]::GetCursorPos([ref]$p) | Out-Null
    if ([Math]::Abs($p.X - $script:mx) -gt 3 -or [Math]::Abs($p.Y - $script:my) -gt 3) { throw 'マウスが動かされたので中断します' }
}
function Set-Mouse([int]$x, [int]$y) { [TD]::SetCursorPos($x, $y) | Out-Null; [TD]::mouse_event(1, 0, 0, 0, [UIntPtr]::Zero); $script:mx = $x; $script:my = $y }
function Move-Mouse([int]$x, [int]$y, [int]$steps = 14, [int]$ms = 12) {
    Assert-Mouse
    $sx = $script:mx; $sy = $script:my
    for ($i = 1; $i -le $steps; $i++) { Set-Mouse ([int]($sx + ($x - $sx) * $i / $steps)) ([int]($sy + ($y - $sy) * $i / $steps)); Start-Sleep -Milliseconds $ms }
}
function Press { Assert-Mouse; [TD]::mouse_event(2, 0, 0, 0, [UIntPtr]::Zero); $script:down = $true; Start-Sleep -Milliseconds 120 }
function Release { if ($script:down) { [TD]::mouse_event(4, 0, 0, 0, [UIntPtr]::Zero); $script:down = $false; Start-Sleep -Milliseconds 700 } }
function Send($keys, $ms = 400) { Assert-Mouse; [System.Windows.Forms.SendKeys]::SendWait($keys); Start-Sleep -Milliseconds $ms }

# --- MemoPad の状態
function Windows { @([TD]::Windows([uint32]$script:p.Id)) }
function Rect([IntPtr]$h) { $r = New-Object TD+RECT; [TD]::GetWindowRect($h, [ref]$r) | Out-Null; $r }
function Tabs([IntPtr]$h) { @($AE::FromHandle($h).FindAll($TS::Descendants, $tabCond) | ForEach-Object { $_.Current } | Sort-Object { $_.BoundingRectangle.Left }) }
function Names([IntPtr]$h) { (Tabs $h | ForEach-Object { $_.Name -replace '\.txt', '' }) -join ' ' }
function TabPoint([IntPtr]$h, [int]$i) { $r = (Tabs $h)[$i].BoundingRectangle; , @([int]($r.Left + $r.Width * 0.3), [int]($r.Top + $r.Height / 2)) }
function Other([IntPtr]$h) { Windows | Where-Object { $_ -ne $h } | Select-Object -First 1 }
function Activate([IntPtr]$h) {
    [TD]::SetForegroundWindow($h) | Out-Null; Start-Sleep -Milliseconds 500
    if ([TD]::GetForegroundWindow() -ne $h) { throw '前面に出せませんでした' }
    # IME を閉じる（オンのままだと送った英字が未確定の文字になる）
    [TD]::SendMessageW([TD]::ImmGetDefaultIMEWnd($h), 0x283, [IntPtr]6, [IntPtr]0) | Out-Null
}
function Grab([IntPtr]$h, [int]$i) { $q = TabPoint $h $i; if ($script:mx -ge 0) { Assert-Mouse }; Set-Mouse $q[0] $q[1]; Start-Sleep -Milliseconds 200; Press }
function Shot($name, $x = 0, $y = 0, $w = 2560, $hgt = 1368) { if ($ShotDir) { [TD]::Shot((Join-Path $ShotDir "$name.png"), $x, $y, $w, $hgt) } }
function Start-App([string[]]$names) {
    New-Item -ItemType Directory -Force $WorkDir | Out-Null
    $files = foreach ($n in $names) { $f = Join-Path $WorkDir "$n.txt"; [IO.File]::WriteAllText($f, "$n の本文", (New-Object Text.UTF8Encoding($false))); "`"$f`"" }
    $script:p = Start-Process $ExePath -ArgumentList $files -PassThru
    for ($i = 0; $i -lt 60; $i++) { Start-Sleep -Milliseconds 250; $w = Windows; if ($w.Count -gt 0 -and (Tabs $w[0]).Count -eq $names.Count) { break } }
    $h = (Windows)[0]
    if (-not $h) { throw 'ウィンドウが出ません' }
    [TD]::ShowWindow($h, 9) | Out-Null
    [TD]::MoveWindow($h, 200, 160, 1300, 760, $true) | Out-Null
    Activate $h
    $h
}

$settings = Join-Path $env:APPDATA 'MemoPad\settings.json'
$backup = if (Test-Path $settings) { [IO.File]::ReadAllBytes($settings) } else { $null }
if ($ShotDir) { New-Item -ItemType Directory -Force $ShotDir | Out-Null }
$script:p = $null
try {
    Wait-Idle
    $h = Start-App 'a', 'b', 'c', 'd'

    Write-Output '== 並べ替え =='
    Check '最初の並び' ((Names $h) -eq 'a b c d') (Names $h)
    $to = TabPoint $h 2
    Grab $h 0; Move-Mouse ($to[0] + 60) $to[1]; Shot '1-reorder'; Release
    Check 'a を c の右へ' ((Names $h) -eq 'b c a d') (Names $h)
    $to = TabPoint $h 0
    Grab $h 3; Move-Mouse ($to[0] - 80) ($to[1] + 15); Release
    Check 'd を先頭へ（上下に少しぶれても並べ替え）' ((Names $h) -eq 'd b c a') (Names $h)
    $to = TabPoint $h 3
    Grab $h 0; Move-Mouse $to[0] $to[1]; Send '{ESC}'; $mid = Names $h; Release
    Check 'Esc で元の順番に戻る' ($mid -eq 'd b c a' -and (Names $h) -eq 'd b c a') "Esc の直後: $mid ／ 放した後: $(Names $h)"
    Check 'ウィンドウは 1 つのまま' ((Windows).Count -eq 1) "$((Windows).Count) 個"

    Write-Output '== 切り離し =='
    Grab $h 1; Release; Activate $h   # b を選ぶ
    Send '^{END}'; Send 'xyz'
    Check 'b を編集した' ([TD]::Text($h) -eq '*b.txt - MemoPad') ([TD]::Text($h))
    $grabbed = (Tabs $h)[1].BoundingRectangle
    Grab $h 1; $q = @($script:mx, $script:my)
    Move-Mouse ($q[0] + 500) ($q[1] + 420) 25; Start-Sleep -Milliseconds 400; Shot '2-tearoff'; Release
    $n = Other $h
    Check 'ウィンドウが 2 つになる' ((Windows).Count -eq 2) "$((Windows).Count) 個"
    Check '残りのタブ' ((Names $h) -eq 'd c a') (Names $h)
    Check '切り離した側は b だけ（未保存の印も残る）' ((Names $n) -eq '● b' -and [TD]::Text($n) -eq '*b.txt - MemoPad') "$(Names $n) ／ $([TD]::Text($n))"
    $r = (Tabs $n)[0].BoundingRectangle
    $dx = $script:mx - $r.Left - ($q[0] - $grabbed.Left); $dy = $script:my - $r.Top - ($q[1] - $grabbed.Top)
    Check 'つかんだ場所がマウスの真下のまま' ([Math]::Abs($dx) -le 2 -and [Math]::Abs($dy) -le 2) "ずれ $dx, $dy px"
    $a = Rect $h; $b = Rect $n
    Check '大きさは元のウィンドウと同じ' (($a.Right - $a.Left) -eq ($b.Right - $b.Left) -and ($a.Bottom - $a.Top) -eq ($b.Bottom - $b.Top)) "$($b.Right - $b.Left)x$($b.Bottom - $b.Top)"
    Check '切り離した側が前面' ([TD]::GetForegroundWindow() -eq $n) ''
    Send '^z'
    Check '元に戻すの履歴が残っている' ([TD]::Text($n) -eq 'b.txt - MemoPad') ([TD]::Text($n))
    Send 'q'
    Check 'そのまま文字が打てる' ([TD]::Text($n) -eq '*b.txt - MemoPad') ([TD]::Text($n))
    Activate $h; Send 'q'
    Check '元のウィンドウに戻ってもそのまま打てる' ([TD]::Text($h) -eq '*c.txt - MemoPad') ([TD]::Text($h))
    Send '^z'

    Write-Output '== 元のウィンドウへ戻す =='
    Activate $n; $to = TabPoint $h 1
    Grab $n 0; Move-Mouse ($to[0] - 40) $to[1] 25; Start-Sleep -Milliseconds 400; Shot '3-merge'
    Check '重ねた時点で並びに入る' ((Names $h) -eq 'd ● b c a') (Names $h)
    Move-Mouse ($to[0] - 40) ($to[1] + 400) 20; Start-Sleep -Milliseconds 300
    Check '離すとまた別ウィンドウに戻る' ((Names $h) -eq 'd c a' -and (Names $n) -eq '● b' -and [TD]::Text($h) -eq 'c.txt - MemoPad') "$(Names $h) ／ $(Names $n) ／ $([TD]::Text($h))"
    Move-Mouse ($to[0] + 420) $to[1] 20; Check '右端まで運ぶと順番も変わる' ((Names $h) -eq 'd c a ● b') (Names $h)
    Move-Mouse ($to[0] - 40) $to[1] 15; Release
    Check 'ウィンドウが 1 つに戻る' ((Windows).Count -eq 1) "$((Windows).Count) 個"
    Check '落とした位置に入る' ((Names $h) -eq 'd ● b c a') (Names $h)
    Check '移ったタブが選ばれる' ([TD]::Text($h) -eq '*b.txt - MemoPad') ([TD]::Text($h))
    Send '^z'
    Check '戻したあとも元に戻すが効く' ([TD]::Text($h) -eq 'b.txt - MemoPad') ([TD]::Text($h))

    Write-Output '== Esc で取りやめる =='
    Grab $h 2; Move-Mouse ($script:mx + 300) ($script:my + 400) 20; Start-Sleep -Milliseconds 300
    $mid = (Windows).Count; Send '{ESC}' 700; Release
    Check '引き出してから Esc で元に戻る' ($mid -eq 2 -and (Windows).Count -eq 1 -and (Names $h) -eq 'd b c a') "途中 $mid 個 → $((Windows).Count) 個、$(Names $h)"

    Grab $h 2; Move-Mouse ($script:mx + 100) ($script:my + 400) 20; Start-Sleep -Milliseconds 300
    $to = TabPoint $h 0; Move-Mouse ($to[0] - 60) $to[1] 20; $mid = Names $h; Send '{ESC}' 700; Release
    Check '別の位置に入れてから Esc でも元の順番に戻る' ($mid -eq 'c d b a' -and (Windows).Count -eq 1 -and (Names $h) -eq 'd b c a') "途中 $mid → $(Names $h)"
    Grab $h 1; Move-Mouse ($script:mx + 300) ($script:my + 400) 20; Release; $n = Other $h; $a = Rect $n; $to = TabPoint $h 0
    Activate $n; Grab $n 0; Move-Mouse $to[0] $to[1] 20; Send '{ESC}' 700; Release; $b = Rect $n
    Check 'タブ 1 つのウィンドウを運んで Esc なら、元の場所に戻る' ((Windows).Count -eq 2 -and (Names $n) -eq 'b' -and (Names $h) -eq 'd c a' -and $b.Left -eq $a.Left -and $b.Top -eq $a.Top) "$(Names $h) ／ $(Names $n)、ずれ $($b.Left - $a.Left),$($b.Top - $a.Top)"
    $to = TabPoint $h 1; Grab $n 0; Move-Mouse ($to[0] - 40) $to[1] 20; Release

    Grab $h 1; $x = $script:mx; $y = $script:my
    Set-Mouse ($x + 12) ($y + 6); Start-Sleep -Milliseconds 20; Set-Mouse ($x + 200) ($y + 350)
    [TD]::mouse_event(4, 0, 0, 0, [UIntPtr]::Zero); $script:down = $false; Start-Sleep -Milliseconds 900
    $n = Other $h
    Check 'はじくように引き出してすぐ放しても切り離せる' ((Windows).Count -eq 2 -and (Names $n) -eq 'b') "$((Windows).Count) 個、$(if ($n) { Names $n })"
    $to = TabPoint $h 1; Activate $n; Grab $n 0; Move-Mouse ($to[0] - 40) $to[1] 20; Release
    Check '元の位置に戻せる' ((Windows).Count -eq 1 -and (Names $h) -eq 'd b c a') (Names $h)

    Write-Output '== ドラッグ中にタブを閉じる =='
    Activate $h; Send '^n'; Grab $h 4; Move-Mouse ($script:mx - 250) $script:my; Send '^w' 600
    Check 'ドラッグ中に Ctrl+W で閉じても壊れない' (-not $p.HasExited -and (Names $h) -eq 'd b c a') (Names $h)
    Release

    Write-Output '== 隠れているタブの並びには落とさない =='
    Grab $h 2; Move-Mouse ($script:mx + 200) ($script:my + 500) 20; Release; $n = Other $h          # c を切り離す
    Activate $h
    Grab $h 2; Move-Mouse ($script:mx + 400) ($script:my + 600) 20; Release                           # a を切り離す
    $m = Windows | Where-Object { $_ -ne $h -and $_ -ne $n } | Select-Object -First 1
    $a = Rect $h
    [TD]::MoveWindow($n, $a.Left + 500, $a.Top - 120, 900, 600, $true) | Out-Null                     # c の窓で h のタイトル行の右側を覆う
    Activate $n; Activate $m
    Grab $m 0; Move-Mouse ($a.Left + 800) ($a.Top + 30) 25; Start-Sleep -Milliseconds 300; Shot '5-covered'; Release
    Check '覆われた場所で放しても移らない' ((Windows).Count -eq 3 -and (Names $h) -eq 'd b') "$((Windows).Count) 個、$(Names $h)"

    Write-Output '== 設定は全部のウィンドウにそろう =='
    $wrap = { param($w) [TD]::SendMessageW($script:edit[$w], 2269, [IntPtr]0, [IntPtr]0).ToInt32() }   # SCI_GETWRAPMODE
    $script:edit = @{}; foreach ($w in $h, $n, $m) { $script:edit[$w] = [TD]::Editor($w) }
    $before = & $wrap $n
    Activate $m; Send '%v' 400; Send 'w' 700
    $after = @($h, $n, $m | ForEach-Object { & $wrap $_ })
    Check '右端で折り返すを 1 つで切り替えると全部変わる' ($before -ne $after[0] -and ($after | Select-Object -Unique).Count -eq 1) "前 $before → 後 $($after -join ',')"
    Send '%v' 400; Send 'w' 700

    # a と c を元のウィンドウへ戻す
    foreach ($w in $n, $m) {
        Activate $h; $a = Rect $h; [TD]::MoveWindow($w, $a.Left + 300, $a.Top + 400, 1300, 760, $true) | Out-Null; Activate $w
        $to = (Tabs $h)[-1].BoundingRectangle
        Grab $w 0; Move-Mouse ([int]$to.Right + 20) ([int]($to.Top + 20)) 25; Start-Sleep -Milliseconds 200; Release
    }
    Check '2 つとも右端に戻る' ((Windows).Count -eq 1 -and (Names $h) -eq 'd b c a') "$((Windows).Count) 個、$(Names $h)"

    Write-Output '== 最初のウィンドウを閉じても残る =='
    Grab $h 3; Move-Mouse ($script:mx + 100) ($script:my + 350) 20; Release
    $n = Other $h
    [TD]::PostMessageW($h, 0x10, [IntPtr]0, [IntPtr]0) | Out-Null; Start-Sleep -Milliseconds 800
    Check '最初のウィンドウを閉じても、切り離したほうは残る' (-not $p.HasExited -and (Windows).Count -eq 1 -and (Names $n) -eq 'a') "$((Windows).Count) 個"
    Activate $n; Send 'q'
    Check '残ったウィンドウで文字が打てる' ([TD]::Text($n) -eq '*a.txt - MemoPad') ([TD]::Text($n))
    Send '^z'

    Write-Output '== タブが 1 つのウィンドウ =='
    $a = Rect $n; Grab $n 0; Move-Mouse ($script:mx + 120) ($script:my + 60); Release; $b = Rect $n
    Check 'タブが 1 つなら、つかんでウィンドウごと動く' ((Windows).Count -eq 1 -and ($b.Left - $a.Left) -eq 120 -and ($b.Top - $a.Top) -eq 60) "$($b.Left - $a.Left), $($b.Top - $a.Top)"

    Write-Output '== 左右に並べたとき =='
    Activate $n; $area = [System.Windows.Forms.Screen]::PrimaryScreen.WorkingArea
    Grab $n 0; Move-Mouse ($area.Width / 2) ($area.Height / 2) 20; Move-Mouse 0 ($area.Height / 2) 25; Start-Sleep -Milliseconds 600; Release
    [System.Windows.Forms.SendKeys]::SendWait('{ESC}'); Start-Sleep -Milliseconds 500; $b = Rect $n; $y = [int](($b.Top + $b.Bottom) / 2)
    $edge = @([TD]::Pixel($b.Right - 1, $y), [TD]::Pixel($b.Right - 1, $b.Top + 30), [TD]::Pixel($b.Left, $y))
    Check '左半分に並べると、境目に線が出る' ([TD]::IsWindowArranged($n) -and ($edge | Select-Object -Unique) -eq '757575') ($edge -join ' ')
    $grabbed = (Tabs $n)[0].BoundingRectangle; Grab $n 0; $q = @($script:mx, $script:my)
    Move-Mouse ($q[0] + 500) ($q[1] + 300) 20; $a = Rect $n; Send '{ESC}' 700; Release; $c = Rect $n
    Check 'つかんで動かしてから Esc なら、並べた状態に戻る' (($a.Right - $a.Left) -eq 1300 -and [TD]::IsWindowArranged($n) -and "$($c.Left),$($c.Top),$($c.Right),$($c.Bottom)" -eq "$($b.Left),$($b.Top),$($b.Right),$($b.Bottom)" -and [TD]::Pixel($c.Right - 1, $y) -eq '757575') "($($c.Left),$($c.Top)) $($c.Right - $c.Left)x$($c.Bottom - $c.Top)"
    Grab $n 0; $q = @($script:mx, $script:my)
    Move-Mouse ($q[0] + 500) ($q[1] + 300) 20; Start-Sleep -Milliseconds 200; Release; $b = Rect $n; $r = (Tabs $n)[0].BoundingRectangle
    $dx = $script:mx - $r.Left - ($q[0] - $grabbed.Left); $dy = $script:my - $r.Top - ($q[1] - $grabbed.Top)
    Check '並べた状態からタブをつかむと、元の大きさに戻って付いてくる' (($b.Right - $b.Left) -eq 1300 -and ($b.Bottom - $b.Top) -eq 760 -and [Math]::Abs($dx) -le 2 -and [Math]::Abs($dy) -le 2) "$($b.Right - $b.Left)x$($b.Bottom - $b.Top)、ずれ $dx, $dy px"
    Check '線は消える' ([TD]::Pixel($b.Right - 1, [int](($b.Top + $b.Bottom) / 2)) -ne '757575') ''

    Write-Output '== 最大化 =='
    Activate $n; [TD]::ShowWindow($n, 3) | Out-Null; Start-Sleep -Milliseconds 600
    $grabbed = (Tabs $n)[0].BoundingRectangle; Grab $n 0; $q = @($script:mx, $script:my)
    Move-Mouse ($q[0] + 400) ($q[1] + 300) 25; Start-Sleep -Milliseconds 300; Release; $b = Rect $n; $r = (Tabs $n)[0].BoundingRectangle
    $dx = $script:mx - $r.Left - ($q[0] - $grabbed.Left); $dy = $script:my - $r.Top - ($q[1] - $grabbed.Top)
    Check '最大化中につかむと、元の大きさに戻って付いてくる' (($b.Right - $b.Left) -eq 1300 -and $b.Top -gt 200 -and [Math]::Abs($dx) -le 2 -and [Math]::Abs($dy) -le 2) "$($b.Right - $b.Left)x$($b.Bottom - $b.Top)、ずれ $dx, $dy px"
    Send '^n'
    [TD]::ShowWindow($n, 3) | Out-Null; Start-Sleep -Milliseconds 600
    Grab $n 1; Move-Mouse ($script:mx + 500) ($script:my + 500) 25; Start-Sleep -Milliseconds 300; Shot '4-maximized'; Release
    $m = Other $n; $b = if ($m) { Rect $m }
    Check '最大化していても切り離せる（切り離した側は普通の大きさ）' ((Windows).Count -eq 2 -and ($b.Right - $b.Left) -lt 2000) "$($b.Right - $b.Left)x$($b.Bottom - $b.Top)"
    [TD]::PostMessageW($n, 0x10, [IntPtr]0, [IntPtr]0) | Out-Null; Start-Sleep -Milliseconds 600
    [TD]::PostMessageW($m, 0x10, [IntPtr]0, [IntPtr]0) | Out-Null
    Check '最後のウィンドウを閉じるとプロセスが終わる' ($p.WaitForExit(5000)) "終了コード $($p.ExitCode)"
}
finally {
    if ($script:down) { [TD]::mouse_event(4, 0, 0, 0, [UIntPtr]::Zero) }
    if ($script:p -and -not $script:p.HasExited) { Stop-Process -Id $script:p.Id -Force; Start-Sleep -Milliseconds 300 }
    if ($null -ne $backup) { [IO.File]::WriteAllBytes($settings, $backup) }
}
Write-Output "結果: OK $($script:ok) 件 / NG $($script:ng) 件"

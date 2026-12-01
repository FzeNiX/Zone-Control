using System.Windows;
using System.Windows.Threading;
using ZoneCore.Hid;
using ZoneCore.Power;
using ZonePanel.Services;
using static ZonePanel.Loc;

namespace ZonePanel;

/// <summary>
/// Per-game profiles. Every 2 s the foreground process is checked (shell/launchers ignored). When a game with a
/// profile is in front, the current values of exactly the fields the profile sets are remembered (baseline) and the
/// profile is applied; it stays while the game runs (alt-tab keeps it) and the baseline comes back when it exits.
/// "Save for this game" stores the current settings; the baseline then is the state from when the game was first seen.
/// </summary>
public partial class MainWindow
{
    private readonly GameProfileStore _profiles = GameProfileStore.Load();
    private readonly DispatcherTimer _gameTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly Dictionary<string, GameProfile> _firstSeen = new(StringComparer.OrdinalIgnoreCase);
    private string? _lastGame, _activeGame;
    private GameProfile? _baseline;
    private bool _profileBusy;

    private void InitProfiles()
    {
        _gameTimer.Tick += async (_, _) => await GameTick();
        _gameTimer.Start();
        UpdateGameCard();
    }

    private async Task GameTick()
    {
        if (_profileBusy) return;
        _profileBusy = true;
        try
        {
            var fg = GameDetector.ForegroundExe();
            if (fg != null && fg != _lastGame)
            {
                _lastGame = fg;
                // Remember how things were before this game, so a profile saved later can be undone on exit.
                if (!_firstSeen.ContainsKey(fg) && !_profiles.Games.ContainsKey(fg))
                    _firstSeen[fg] = await CaptureAsync(null, includeButtons: true);
            }
            foreach (var gone in _firstSeen.Keys.Where(k => k != _activeGame && !GameDetector.IsRunning(k)).ToList()) _firstSeen.Remove(gone);

            string? want =
                _lastGame != null && _profiles.Games.ContainsKey(_lastGame) && GameDetector.IsRunning(_lastGame) ? _lastGame :
                _activeGame != null && _profiles.Games.ContainsKey(_activeGame) && GameDetector.IsRunning(_activeGame) ? _activeGame :
                null;
            if (want == _activeGame) { UpdateGameCard(); return; }

            if (_activeGame != null && _baseline != null)
            {
                await ApplyAsync(_baseline);
                Status(L("{0} đã thoát: trả lại cài đặt trước đó", _activeGame));
            }
            _activeGame = null;
            _baseline = null;
            if (want != null)
            {
                var p = _profiles.Games[want];
                _baseline = await CaptureAsync(p, includeButtons: true);
                await ApplyAsync(p);
                _activeGame = want;
                Status(L("Đã áp hồ sơ {0}", want));
            }
            UpdateGameCard();
        }
        catch (Exception e) { Status(L("Hồ sơ game lỗi: ") + e.Message); }
        finally { _profileBusy = false; }
    }

    /// <summary>Current values. <paramref name="fieldsOf"/> null = everything; otherwise only fields that profile sets.</summary>
    private async Task<GameProfile> CaptureAsync(GameProfile? fieldsOf, bool includeButtons)
    {
        var r = new GameProfile();
        bool all = fieldsOf == null;
        if ((all || fieldsOf!.Tdp != null) && Hardware.TdpAvailable)
        {
            var (tdp, _) = await _hw.ReadTdpAsync();
            if (!all && Hardware.ServiceAvailable && _hw.LastDesiredTdp == null) r.TdpUnmanaged = true; // baseline: service was idle
            else if (tdp != null) r.Tdp = Math.Round(tdp.Limits.Stapm);
        }
        var snap = await _hw.ReadAsync();
        if (all || fieldsOf!.PowerMode != null) r.PowerMode = snap.PowerMode is { } pm and not PowerModeKind.Unknown ? pm.ToString() : null;
        if (all || fieldsOf!.Epp != null) r.Epp = snap.Epp?.Ac;
        if ((all || fieldsOf!.FanMode != null) && _hw.LastFanMode != null) { r.FanMode = _hw.LastFanMode; r.FanDuty = _hw.LastFanFixedDuty; }
        var g = _cfg.Gyro;
        if (all || fieldsOf!.GyroEnabled != null) r.GyroEnabled = g.Enabled;
        if (all || fieldsOf!.GyroActivation != null) r.GyroActivation = g.Activation;
        if (all || fieldsOf!.GyroFullScaleDps != null) r.GyroFullScaleDps = g.FullScaleDps;
        if (all || fieldsOf!.GyroInvertX != null) r.GyroInvertX = g.InvertX;
        if (all || fieldsOf!.GyroInvertY != null) r.GyroInvertY = g.InvertY;
        if (includeButtons)
        {
            try
            {
                var which = all ? Enum.GetValues<PadButton>() : (fieldsOf!.Buttons?.Keys.Select(Enum.Parse<PadButton>).ToArray() ?? Array.Empty<PadButton>());
                var dict = new Dictionary<string, string>();
                foreach (var b in which)
                {
                    var m = await _hw.GetButtonMapAsync(b);
                    // A full capture keeps only non-default mappings; a baseline keeps exactly the buttons asked for.
                    if (!all || !m.Raw.SequenceEqual(ButtonMapping.Default(b).Raw)) dict[b.ToString()] = Convert.ToHexString(m.Raw);
                }
                if (dict.Count > 0) r.Buttons = dict;
            }
            catch (Exception) { /* controller unavailable: profile without buttons */ }
        }
        return r;
    }

    private async Task ApplyAsync(GameProfile p)
    {
        if (p.TdpUnmanaged == true && Hardware.ServiceAvailable) await _hw.ClearTdpAsync();
        else if (p.Tdp is double t && Hardware.TdpAvailable) await _hw.SetTdpAsync(Math.Clamp(t, _cfg.TdpMin, _cfg.TdpMax));
        if (p.PowerMode != null && Enum.TryParse<PowerModeKind>(p.PowerMode, out var pm)) await _hw.SetPowerModeAsync(pm);
        if (p.Epp is uint e) await _hw.SetEppAsync(e);
        if (p.FanMode != null && Hardware.ServiceAvailable) await _hw.SetFanAsync(p.FanMode.ToLowerInvariant(), p.FanMode == "Fixed" ? p.FanDuty : null);
        var g = _cfg.Gyro;
        if (p.GyroActivation != null) g.Activation = p.GyroActivation;
        if (p.GyroFullScaleDps is double d) g.FullScaleDps = d;
        if (p.GyroInvertX is bool ix) g.InvertX = ix;
        if (p.GyroInvertY is bool iy) g.InvertY = iy;
        LoadGyroOptions();
        if (p.GyroEnabled is bool on && on != (GyroBtn.IsChecked == true))
        {
            g.Enabled = on;
            _suppress = true; GyroBtn.IsChecked = on; GyroBtn.Content = L(on ? "Bật" : "Tắt"); _suppress = false;
            await SetGyro(on);
        }
        if (p.Buttons != null)
            foreach (var (name, hex) in p.Buttons)
                if (Enum.TryParse<PadButton>(name, out var b))
                    await _hw.SetButtonMapAsync(b, new ButtonMapping { Raw = Convert.FromHexString(hex) });
        _userTouched.Clear();
        _ = Refresh(full: true);
    }

    private void UpdateGameCard()
    {
        var game = _activeGame ?? _lastGame;
        GameText.Text = game ?? L("chưa thấy game");
        GameProfileText.Text = _activeGame != null
            ? L("Đang dùng hồ sơ: ") + _profiles.Games[_activeGame]
            : game != null && _profiles.Games.TryGetValue(game, out var p) ? L("Có hồ sơ (game chưa chạy): ") + p
            : L("Chưa có hồ sơ. Chỉnh xong trong game rồi bấm Lưu.");
        GameDelBtn.IsEnabled = game != null && _profiles.Games.ContainsKey(game);
        GameSaveBtn.IsEnabled = game != null;
    }

    /// <summary>
    /// Headless check over SSH (no foreground window there): pretend <paramref name="exe"/> is the game, apply a
    /// temporary profile while it runs, revert when it exits. The temporary profile is removed afterwards.
    /// </summary>
    public async Task ProfileSelfTest(string exe, GameProfile p, Func<Task> startGame, Func<Task> stopGame, Action<string> log)
    {
        bool had = _profiles.Games.TryGetValue(exe, out var old);
        _profiles.Games[exe] = p;
        try
        {
            await startGame();
            _lastGame = exe;
            await GameTick();
            log($"active={_activeGame} baseline={_baseline}");
            await Task.Delay(8000); // time for an outside observer (zonectl) to look
            await stopGame();
            await Task.Delay(500);
            await GameTick();
            log($"after exit active={_activeGame ?? "none"}");
        }
        finally
        {
            if (had) _profiles.Games[exe] = old!; else _profiles.Games.Remove(exe);
        }
    }

    private void GameSave_Click(object sender, RoutedEventArgs e) => _ = Guard(async () =>
    {
        var game = _activeGame ?? _lastGame;
        if (game == null) { Status(L("Chưa thấy game nào: mở game rồi bấm nút ZOTAC.")); return; }
        _profileBusy = true;
        try
        {
            var p = await CaptureAsync(null, includeButtons: true);
            _profiles.Games[game] = p;
            _profiles.Save();
            if (_activeGame == null && GameDetector.IsRunning(game))
            {
                // The profile is already "applied" (it is the current state); undo to the state from before the game.
                _activeGame = game;
                _baseline = _firstSeen.TryGetValue(game, out var first) ? first : null;
            }
            Status(L("Đã lưu hồ sơ {0}: {1}", game, p));
        }
        finally { _profileBusy = false; UpdateGameCard(); }
    });

    private void GameDelete_Click(object sender, RoutedEventArgs e) => _ = Guard(async () =>
    {
        var game = _activeGame ?? _lastGame;
        if (game == null || !_profiles.Games.Remove(game)) return;
        _profiles.Save();
        if (_activeGame == game && _baseline != null) await ApplyAsync(_baseline);
        if (_activeGame == game) { _activeGame = null; _baseline = null; }
        Status(L("Đã xoá hồ sơ {0}", game));
        UpdateGameCard();
    });
}

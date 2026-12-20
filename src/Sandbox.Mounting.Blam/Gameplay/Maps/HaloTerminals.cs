using System;
using System.Reflection;
using HaloShared;
using Sandbox.Mounting.Blam;
using Sandbox.Mounting.Blam.Gen3;
using Sandbox.UI;

namespace HaloWeapons;

// Discovers placed Halo 3 Forerunner terminals (tagged "halo3_terminal") in loaded Halo 3 scenes
// and attaches interactive HaloTerminal components so players can press Use to access them.
public sealed class HaloTerminals : GameObjectSystem<HaloTerminals> {
	const float ScanIntervalSeconds = 1.0f;

	readonly HashSet<GameObject> _attached = new();
	TimeUntil _nextScan;

	public HaloTerminals( Scene scene ) : base( scene ) {
		Listen( Stage.StartUpdate, 0, Update, "Halo.Terminals" );
	}

	public override void Dispose() {
		HaloTerminal.StopActiveAudioLog();
		base.Dispose();
	}

	void Update() {
		if ( !Game.IsPlaying || Scene.IsEditor ) return;
		if ( _nextScan > 0f ) return;
		_nextScan = ScanIntervalSeconds;

		if ( _attached.Count > 0 )
			_attached.RemoveWhere( go => !go.IsValid() );

		foreach ( var go in Scene.FindAllWithTag( "halo3_terminal" ) ) {
			if ( !go.IsValid() || !go.Active ) continue;
			if ( !go.Tags.Has( "halo3_terminal", false ) ) continue;
			if ( _attached.Contains( go ) ) continue;

			// Looked at again on the next scan until its map's marker and mount are there; only games whose profile asks for interactive terminals.
			var game = HaloSceneMarkers.GameAt( go );
			if ( Gen3Mount.Find( game ) is not { } mount ) continue;
			_attached.Add( go );
			if ( !mount.Profile.Terminals ) continue;

			if ( go.Components.Get<HaloTerminal>() is null ) {
				var terminal = go.AddComponent<HaloTerminal>();
				terminal.GameIdent = game;
				terminal.ConfigureFromPlacement( go );
			}
		}
	}
}

// Interactive Halo 3 Forerunner terminal or ODST Superintendent audio-log kiosk/payphone.
[Title( "Halo 3 Terminal" ), Icon( "terminal" )]
public sealed class HaloTerminal : Component, Component.IPressable {
	sealed record LoreEntry( string Code, string Header, string Excerpt, bool Corrupted = false, string AudioTag = null );

	static readonly LoreEntry[] Archives = [
		new( "TERMINAL 01 // 070_WASTE", "L: <E2-M17/0> — LIBRARIAN TO DIDACT", "The Array is ready, my love. The Mantle demands our final sacrifice before the Flood consumes the ecumene." ),
		new( "TERMINAL 02 // 070_WASTE", "D: <E2-M17/1> — DIDACT TO LIBRARIAN", "Seven rings await activation across the galaxy. The Ark stands beyond their reach, holding what remains of life." ),
		new( "TERMINAL 03 // 070_WASTE", "MENDICANT BIAS // CONTENDER-CLASS AI", "43 years of interrogation with the Gravemind have shown me the truth. Your Mantle is a lie.", Corrupted: true ),
		new( "TERMINAL 04 // 100_CITADEL", "L: <E2-M17/3> — INDEXING COMPLETE", "All specimens cataloged on Installation 00. I remain behind on Erde-Tyrene to watch the final firing." ),
		new( "TERMINAL 05 // 100_CITADEL", "D: <E2-M17/4> — FIRING SEQUENCE ARMED", "Offensive Bias has engaged the traitor fleet. When the pulse clears, the Reclaimers will inherit what we built." ),
		new( "TERMINAL 06 // 100_CITADEL", "MENDICANT BIAS // FINAL TRANSMISSION", "I will spend the rest of eternity making amends. You are the child of my makers — inheritor of all they left behind.", Corrupted: true ),
		new( "TERMINAL 07 // 120_HALO", "00-00 // INSTALLATION 04B ARCHIVE", "Fragment detected. Forgive me, Reclaimer — I have brought you here so you may finish what we began." ),
	];

	// ODST's 30 Superintendent audio logs (Sadie's Story, Circles 1-9) mapped to their real sound/dialog/arg tags.
	static readonly LoreEntry[] OdstAudioLogs = BuildOdstAudioLogs();

	static readonly string[] OdstCircleNames = [
		"Circle 1 — New Mombasa Transit",
		"Circle 2 — Old Mombasa",
		"Circle 3 — Evacuation",
		"Circle 4 — Commissioner Kinsler",
		"Circle 5 — The Precinct",
		"Circle 6 — NMPD Detour",
		"Circle 7 — Riot Control",
		"Circle 8 — Underground",
		"Circle 9 — Data Center",
	];

	static readonly Color OdstAccent = new( 0.98f, 0.84f, 0.20f );
	static readonly Color ReachAccent = new( 0.45f, 0.82f, 1.0f );
	static SoundHandle _activeAudioLog;

	internal static void StopActiveAudioLog() {
		_activeAudioLog?.Stop();
		_activeAudioLog = null;
	}

	static LoreEntry[] BuildOdstAudioLogs() {
		var list = new List<LoreEntry>( 30 );
		var n = 1;
		for ( var circle = 1; circle <= 9; circle++ ) {
			var arcs = circle == 9 ? 6 : 3;
			for ( var arc = 1; arc <= arcs; arc++ ) {
				list.Add( new LoreEntry(
					$"COMM LOG {n:D2} // CIRCLE {circle}, ARC {arc}",
					$"SUPERINTENDENT // {OdstCircleNames[circle - 1].ToUpperInvariant()}",
					$"Sadie's Story — Circle {circle}, Arc {arc} downloaded to VISR COMM database.",
					Corrupted: false,
					AudioTag: $"sound/dialog/arg/cir{circle}_arc{arc}0" ) );
				n++;
			}
		}
		return list.ToArray();
	}

	bool IsOdst => string.Equals( GameIdent, "halo3odst", StringComparison.OrdinalIgnoreCase );
	bool IsReach => string.Equals( GameIdent, "haloreach", StringComparison.OrdinalIgnoreCase );
	LoreEntry[] Entries => IsOdst ? OdstAudioLogs : Archives;

	/// <summary>Ident of the Gen3 game whose map placed this terminal.</summary>
	[Property] public string GameIdent { get; set; } = "halo3";
	[Property] public int TerminalIndex { get; set; } = -1;

	TimeUntil _cooldown;
	GameObject _ambientLoop;
	bool _accessed;
	string _reachDataKey;
	int _reachPage;

	internal void ConfigureFromPlacement( GameObject go ) {
		if ( IsReach && go.IsValid() ) {
			foreach ( var tag in go.Tags ) {
				if ( tag.StartsWith( "datapad_", StringComparison.OrdinalIgnoreCase ) ) {
					_reachDataKey = tag;
					break;
				}
			}
		}
		TerminalIndex = ParseTerminalIndex( go?.Name );
		EnsureInteractCollider();
		StartAmbientLoop();
	}

	protected override void OnStart() {
		EnsureInteractCollider();
		StartAmbientLoop();
	}

	protected override void OnDestroy() {
		if ( _ambientLoop.IsValid() ) _ambientLoop.Destroy();
		_ambientLoop = null;
	}

	void EnsureInteractCollider() {
		if ( Components.Get<Collider>( FindMode.EverythingInSelfAndDescendants ) is { IsValid: true } )
			return;
		var box = AddComponent<BoxCollider>();
		if ( IsReach ) {
			box.Scale = new Vector3( 28f, 28f, 28f );
			box.Center = new Vector3( 0f, 0f, 12f );
		}
		else {
			box.Scale = new Vector3( 36f, 44f, 88f );
			box.Center = new Vector3( 0f, 0f, 44f );
		}
		box.Static = true;
	}

	void StartAmbientLoop() {
		if ( Application.IsHeadless || _ambientLoop.IsValid() || IsReach ) return;
		var sounds = Gen3Mount.Find( GameIdent )?.Sounds;
		if ( sounds is null ) return;

		LoopingSoundResources resources;
		if ( IsReach ) {
			var data = Gen3Mount.Find( GameIdent )?.TerminalFor( _reachDataKey );
			var soundPath = !string.IsNullOrEmpty( data?.ActivationSound )
				? $"mount://{GameIdent}/{data.ActivationSound.Replace( '\\', '/' )}.sound"
				: $"mount://{GameIdent}/sound/device_machines/omaha/terminals_reach/activation.sound";
			HaloMountAssets.PlaySound( pos, isLocal, soundPath );
			HaloMountAssets.FlashLight( Scene, pos, ReachAccent, 120f, 0.35f );

			if ( isLocal ) {
				var isVault = data?.Action?.Contains( "vault", StringComparison.OrdinalIgnoreCase ) == true
					|| data?.TagName?.Contains( "vault", StringComparison.OrdinalIgnoreCase ) == true;
				var label = FormatReachTitle( data?.TagName ?? GameObject.Name, isVault );
				var pageCount = data?.Pages?.Count ?? 0;
				var pageIndex = pageCount > 0 ? _reachPage % pageCount : 0;
				var code = pageCount > 0 ? $"{label} // PAGE {pageIndex + 1} OF {pageCount}" : label;
				var header = isVault ? "ONI VAULT DATABASE" : "UNSC DATA PAD";
				var body = pageCount > 0 ? data.Pages[pageIndex] : "Data Pad archive unlocked.";
				if ( body.Length > 900 ) body = body[..897] + "...";
				HaloTerminalHud.Show( Scene, code, header, body, corrupted: false, accentOverride: ReachAccent, seconds: 12f );
				if ( pageCount > 1 ) _reachPage = (pageIndex + 1) % pageCount;
			}
			_accessed = true;
			return true;
		}
		else if ( IsOdst ) {
			var isPhone = GameObject.Name.Contains( "phone", StringComparison.OrdinalIgnoreCase );
			resources = isPhone
				? sounds.GetLoopingSound( "sound/device_machines/atlas/arg_nav_objects/arg_phone/arg_phone" )
				: sounds.GetLoopingSound( "sound/levels/atlas/h100/sound_scenery/monitor_virgil/monitor_virgil" );
		}
		else {
			resources = sounds.GetLoopingSound( "sound/device_machines/terminals/terminal_loop/terminal_loop" );
		}
		if ( resources is null ) return;

		_ambientLoop = Scene.CreateLocalObject( "halo3_terminal_loop" );
		_ambientLoop.SetParent( GameObject, false );
		_ambientLoop.LocalPosition = Vector3.Up * 44f;
		LevelSoundPoints.AddLoopingSound( _ambientLoop, resources, null, Random.Shared );
	}

	int ParseTerminalIndex( string name ) {
		if ( IsOdst ) return ParseOdstLogIndex( name );
		if ( string.IsNullOrEmpty( name ) ) return 0;
		for ( var i = 1; i <= Archives.Length; i++ ) {
			if ( name.Contains( $"terminal_{i}", StringComparison.OrdinalIgnoreCase )
				|| name.Contains( $"terminal {i}", StringComparison.OrdinalIgnoreCase ) )
				return i - 1;
		}
		if ( name.Contains( "cell_b", StringComparison.OrdinalIgnoreCase ) ) return 3;
		if ( name.Contains( "lock_a", StringComparison.OrdinalIgnoreCase ) ) return 4;
		if ( name.Contains( "lock_c", StringComparison.OrdinalIgnoreCase ) ) return 5;
		return Math.Abs( name.GetHashCode() ) % Archives.Length;
	}

	// Maps ODST arg_device_sc110_01..sc150_05 placements sequentially to logs 0..28 and Data Hive's arg_device_l200_01 to log 29.
	static int ParseOdstLogIndex( string name ) {
		if ( string.IsNullOrEmpty( name ) ) return 0;
		if ( name.Contains( "l200", StringComparison.OrdinalIgnoreCase ) ) return 29;
		var sectors = (ReadOnlySpan<string>)["sc110", "sc120", "sc130", "sc140", "sc150"];
		for ( var s = 0; s < sectors.Length; s++ ) {
			var idx = name.IndexOf( sectors[s], StringComparison.OrdinalIgnoreCase );
			if ( idx < 0 ) continue;
			var after = idx + sectors[s].Length;
			if ( after + 3 <= name.Length && name[after] == '_'
				&& int.TryParse( name.AsSpan( after + 1, 2 ), out var slot ) && slot >= 1 )
				return Math.Clamp( s * 6 + (slot - 1), 0, OdstAudioLogs.Length - 1 );
		}
		return Math.Abs( name.GetHashCode() ) % OdstAudioLogs.Length;
	}

	LoreEntry CurrentEntry() {
		var entries = Entries;
		var index = TerminalIndex >= 0 ? TerminalIndex % entries.Length : ParseTerminalIndex( GameObject.Name );
		return entries[index];
	}

	public bool CanPress( IPressable.Event e ) =>
		e.Source is PlayerController { Health: > 0f } && _cooldown <= 0f;

	public bool Press( IPressable.Event e ) {
		if ( e.Source is not PlayerController player || player.Health <= 0f || _cooldown > 0f )
			return false;

		_cooldown = 1.2f;
		var entry = CurrentEntry();
		var pos = WorldPosition + Vector3.Up * 48f;
		var isLocal = !player.IsProxy;

		if ( IsReach ) {
			var data = Gen3Mount.Find( GameIdent )?.TerminalFor( _reachDataKey );
			var soundPath = !string.IsNullOrEmpty( data?.ActivationSound )
				? $"mount://{GameIdent}/{data.ActivationSound.Replace( '\\', '/' )}.sound"
				: $"mount://{GameIdent}/sound/device_machines/omaha/terminals_reach/activation.sound";
			HaloMountAssets.PlaySound( pos, isLocal, soundPath );
			HaloMountAssets.FlashLight( Scene, pos, ReachAccent, 120f, 0.35f );

			if ( isLocal ) {
				var isVault = data?.Action?.Contains( "vault", StringComparison.OrdinalIgnoreCase ) == true
					|| data?.TagName?.Contains( "vault", StringComparison.OrdinalIgnoreCase ) == true;
				var label = FormatReachTitle( data?.TagName ?? GameObject.Name, isVault );
				var pageCount = data?.Pages?.Count ?? 0;
				var pageIndex = pageCount > 0 ? _reachPage % pageCount : 0;
				var code = pageCount > 0 ? $"{label} // PAGE {pageIndex + 1} OF {pageCount}" : label;
				var header = isVault ? "ONI VAULT DATABASE" : "UNSC DATA PAD";
				var body = pageCount > 0 ? data.Pages[pageIndex] : "Data Pad archive unlocked.";
				if ( body.Length > 900 ) body = body[..897] + "...";
				HaloTerminalHud.Show( Scene, code, header, body, corrupted: false, accentOverride: ReachAccent, seconds: 12f );
				if ( pageCount > 1 ) _reachPage = (pageIndex + 1) % pageCount;
			}
			_accessed = true;
			return true;
		}
		else if ( IsOdst ) {
			HaloMountAssets.PlaySound( pos, isLocal,
				$"mount://{GameIdent}/sound/game_sfx/ui/hud_ui/arg_pickup.sound",
				$"mount://{GameIdent}/sound/device_machines/virgil/virgil_in.sound" );

			if ( isLocal && !string.IsNullOrEmpty( entry.AudioTag ) ) {
				_activeAudioLog?.Stop();
				_activeAudioLog = HaloMountAssets.PlaySound( pos, localOnly: true, $"mount://{GameIdent}/{entry.AudioTag}.sound" );
			}

			HaloMountAssets.FlashLight( Scene, pos, OdstAccent, 180f, 0.45f );

			if ( isLocal )
				HaloTerminalHud.Show( Scene, entry.Code, entry.Header, entry.Excerpt, corrupted: false, accentOverride: OdstAccent );
		}
		else {
			// Play Halo 3 terminal activation / read sound + Forerunner holographic pulse light.
			var sound = _accessed
				? $"mount://{GameIdent}/sound/device_machines/terminals/read.sound"
				: $"mount://{GameIdent}/sound/device_machines/terminals/activation.sound";
			HaloMountAssets.PlaySound( pos, isLocal,
				sound,
				$"mount://{GameIdent}/sound/device_machines/terminals/translation.sound",
				$"mount://{GameIdent}/sound/device_machines/terminals/activation.sound" );

			var lightColor = entry.Corrupted ? new Color( 1.0f, 0.25f, 0.18f ) : new Color( 0.28f, 0.85f, 1.0f );
			HaloMountAssets.FlashLight( Scene, pos, lightColor, 180f, 0.45f );

			if ( isLocal )
				HaloTerminalHud.Show( Scene, entry.Code, entry.Header, entry.Excerpt, entry.Corrupted );
		}

		// Cycle to next archive or audio log if the player accesses the same terminal repeatedly.
		if ( _accessed )
			TerminalIndex = (Math.Max( 0, TerminalIndex ) + 1) % Entries.Length;
		_accessed = true;

		return true;
	}

	static string FormatReachTitle( string tagName, bool isVault ) {
		if ( string.IsNullOrEmpty( tagName ) ) return isVault ? "VAULT" : "DATA PAD";
		var clean = tagName.Replace( "terminal_", "", StringComparison.OrdinalIgnoreCase ).ToUpperInvariant();
		return isVault ? $"VAULT // {clean}" : $"DATA PAD // {clean}";
	}

	public IPressable.Tooltip? GetTooltip( IPressable.Event e ) => IsReach
		? new IPressable.Tooltip( _accessed ? "Next Page" : "Access Data Pad", "terminal", "UNSC Data Pad" ) { Enabled = CanPress( e ) }
		: IsOdst
			? new IPressable.Tooltip( "Access Audio Log", "terminal", _accessed ? "Play next audio log" : "Superintendent COMM" ) { Enabled = CanPress( e ) }
			: new IPressable.Tooltip( "Access Terminal", "terminal", _accessed ? "Read next log" : "Forerunner Archive" ) { Enabled = CanPress( e ) };
}

// Displays a brief, clean Forerunner terminal or ODST Superintendent COMM notification (also mirrors into Sandbox's Notices HUD when running in Sandbox).
public sealed class HaloTerminalHud : PanelComponent {
	Panel _card;
	Label _codeLabel;
	Label _headerLabel;
	Label _bodyLabel;
	RealTimeUntil _hideAt;
	bool _visible;

	public static void Show( Scene scene, string code, string header, string excerpt, bool corrupted, Color? accentOverride = null, float seconds = 7.5f ) {
		if ( scene is null || Application.IsHeadless ) return;

		var accent = accentOverride ?? (corrupted ? new Color( 1.0f, 0.3f, 0.22f ) : new Color( 0.3f, 0.85f, 1.0f ));
		TrySandboxNotice( $"{code}: {header}", accent );

		var hud = scene.GetAllComponents<HaloTerminalHud>().FirstOrDefault();
		if ( !hud.IsValid() ) {
			var go = scene.CreateLocalObject( "halo3_terminal_hud" );
			go.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.Hidden;
			go.AddComponent<ScreenPanel>();
			hud = go.AddComponent<HaloTerminalHud>();
		}

		hud.Display( code, header, excerpt, corrupted, accentOverride, seconds: seconds );
	}

	static void TrySandboxNotice( string text, Color accent ) {
		try {
			var noticesType = AppDomain.CurrentDomain.GetAssemblies()
				.Select( a => a.GetType( "Sandbox.UI.Notices", throwOnError: false ) )
				.FirstOrDefault( t => t is not null );
			var method = noticesType?.GetMethod( "AddNotice", BindingFlags.Public | BindingFlags.Static, null, [typeof( string ), typeof( Color ), typeof( string ), typeof( float )], null );
			method?.Invoke( null, ["terminal", accent, text, 5.5f] );
		}
		catch {
			// Outside Sandbox or Notices signature changed: the terminal card below still shows cleanly.
		}
	}

	protected override void OnStart() {
		BuildLayout();
	}

	void BuildLayout() {
		if ( Panel is null || _card is not null ) return;

		Panel.Style.Position = PositionMode.Absolute;
		Panel.Style.Left = 0;
		Panel.Style.Top = 0;
		Panel.Style.Width = Length.Percent( 100 );
		Panel.Style.Height = Length.Percent( 100 );
		Panel.Style.PointerEvents = PointerEvents.None;
		Panel.Style.JustifyContent = Justify.Center;
		Panel.Style.AlignItems = Align.FlexStart;

		_card = Panel.Add.Panel( "halo3-terminal-card" );
		_card.Style.Position = PositionMode.Absolute;
		_card.Style.Top = Length.Pixels( 56 );
		_card.Style.MaxWidth = Length.Pixels( 680 );
		_card.Style.PaddingLeft = Length.Pixels( 22 );
		_card.Style.PaddingRight = Length.Pixels( 22 );
		_card.Style.PaddingTop = Length.Pixels( 14 );
		_card.Style.PaddingBottom = Length.Pixels( 16 );
		_card.Style.FlexDirection = FlexDirection.Column;
		_card.Style.BackgroundColor = new Color( 0.03f, 0.07f, 0.11f, 0.88f );
		_card.Style.BorderTopWidth = Length.Pixels( 2 );
		_card.Style.BorderBottomWidth = Length.Pixels( 2 );
		_card.Style.BorderLeftWidth = Length.Pixels( 4 );
		_card.Style.BorderTopLeftRadius = Length.Pixels( 4 );
		_card.Style.BorderTopRightRadius = Length.Pixels( 4 );
		_card.Style.BorderBottomLeftRadius = Length.Pixels( 4 );
		_card.Style.BorderBottomRightRadius = Length.Pixels( 4 );
		_card.Style.Display = DisplayMode.None;

		_codeLabel = new Label { Text = "", Classes = "code" };
		_codeLabel.Style.FontSize = Length.Pixels( 12 );
		_codeLabel.Style.FontWeight = 700;
		_codeLabel.Style.MarginBottom = Length.Pixels( 4 );
		_card.AddChild( _codeLabel );

		_headerLabel = new Label { Text = "", Classes = "header" };
		_headerLabel.Style.FontSize = Length.Pixels( 15 );
		_headerLabel.Style.FontWeight = 800;
		_headerLabel.Style.FontColor = Color.White;
		_headerLabel.Style.MarginBottom = Length.Pixels( 6 );
		_card.AddChild( _headerLabel );

		_bodyLabel = new Label { Text = "", Classes = "body" };
		_bodyLabel.Style.FontSize = Length.Pixels( 14 );
		_bodyLabel.Style.FontColor = new Color( 0.85f, 0.94f, 1.0f, 0.95f );
		_card.AddChild( _bodyLabel );
	}

	void Display( string code, string header, string excerpt, bool corrupted, Color? accentOverride, float seconds ) {
		BuildLayout();
		if ( _card is null ) return;

		var accent = accentOverride ?? (corrupted ? new Color( 1.0f, 0.3f, 0.2f ) : new Color( 0.32f, 0.86f, 1.0f ));
		_card.Style.BorderTopColor = accent;
		_card.Style.BorderBottomColor = accent;
		_card.Style.BorderLeftColor = accent;
		_card.Style.BackgroundColor = accentOverride.HasValue
			? new Color( 0.08f, 0.08f, 0.03f, 0.90f )
			: corrupted
				? new Color( 0.11f, 0.03f, 0.03f, 0.90f )
				: new Color( 0.03f, 0.07f, 0.11f, 0.88f );

		_codeLabel.Text = code;
		_codeLabel.Style.FontColor = accent;
		_headerLabel.Text = header;
		_bodyLabel.Text = excerpt;

		_card.Style.Display = DisplayMode.Flex;
		_card.Style.Opacity = 1f;
		_hideAt = seconds;
		_visible = true;
	}

	protected override void OnUpdate() {
		if ( !_visible || _card is null ) return;

		var remaining = (float)_hideAt;
		if ( remaining <= 0f ) {
			_card.Style.Display = DisplayMode.None;
			_visible = false;
			return;
		}

		if ( remaining < 0.75f )
			_card.Style.Opacity = Math.Clamp( remaining / 0.75f, 0f, 1f );
	}
}

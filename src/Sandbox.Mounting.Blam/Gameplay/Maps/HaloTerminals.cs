using System;
using System.Reflection;
using HaloShared;
using Sandbox.Mounting.Blam;
using Sandbox.Mounting.Blam.Halo3;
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
				terminal.ConfigureFromPlacement( go.Name );
			}
		}
	}
}

// Interactive Halo 3 Forerunner terminal: Use tooltip "Access Terminal", activation audio/light effect,
// and a brief Forerunner archive lore/status notification.
[Title( "Halo 3 Terminal" ), Icon( "terminal" )]
public sealed class HaloTerminal : Component, Component.IPressable {
	sealed record LoreEntry( string Code, string Header, string Excerpt, bool Corrupted = false );

	static readonly LoreEntry[] Archives = [
		new( "TERMINAL 01 // 070_WASTE", "L: <E2-M17/0> — LIBRARIAN TO DIDACT", "The Array is ready, my love. The Mantle demands our final sacrifice before the Flood consumes the ecumene." ),
		new( "TERMINAL 02 // 070_WASTE", "D: <E2-M17/1> — DIDACT TO LIBRARIAN", "Seven rings await activation across the galaxy. The Ark stands beyond their reach, holding what remains of life." ),
		new( "TERMINAL 03 // 070_WASTE", "MENDICANT BIAS // CONTENDER-CLASS AI", "43 years of interrogation with the Gravemind have shown me the truth. Your Mantle is a lie.", Corrupted: true ),
		new( "TERMINAL 04 // 100_CITADEL", "L: <E2-M17/3> — INDEXING COMPLETE", "All specimens cataloged on Installation 00. I remain behind on Erde-Tyrene to watch the final firing." ),
		new( "TERMINAL 05 // 100_CITADEL", "D: <E2-M17/4> — FIRING SEQUENCE ARMED", "Offensive Bias has engaged the traitor fleet. When the pulse clears, the Reclaimers will inherit what we built." ),
		new( "TERMINAL 06 // 100_CITADEL", "MENDICANT BIAS // FINAL TRANSMISSION", "I will spend the rest of eternity making amends. You are the child of my makers — inheritor of all they left behind.", Corrupted: true ),
		new( "TERMINAL 07 // 120_HALO", "00-00 // INSTALLATION 04B ARCHIVE", "Fragment detected. Forgive me, Reclaimer — I have brought you here so you may finish what we began." ),
	];

	/// <summary>Ident of the Gen3 game whose map placed this terminal.</summary>
	[Property] public string GameIdent { get; set; } = "halo3";
	[Property] public int TerminalIndex { get; set; } = -1;

	TimeUntil _cooldown;
	GameObject _ambientLoop;
	bool _accessed;

	internal void ConfigureFromPlacement( string objectName ) {
		TerminalIndex = ParseTerminalIndex( objectName );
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
		box.Scale = new Vector3( 36f, 44f, 88f );
		box.Center = new Vector3( 0f, 0f, 44f );
		box.Static = true;
	}

	void StartAmbientLoop() {
		if ( Application.IsHeadless || _ambientLoop.IsValid() ) return;
		var resources = Gen3Mount.Find( GameIdent )?.Sounds.GetLoopingSound( "sound/device_machines/terminals/terminal_loop/terminal_loop" );
		if ( resources is null ) return;

		_ambientLoop = Scene.CreateLocalObject( "halo3_terminal_loop" );
		_ambientLoop.SetParent( GameObject, false );
		_ambientLoop.LocalPosition = Vector3.Up * 44f;
		LevelSoundPoints.AddLoopingSound( _ambientLoop, resources, null, Random.Shared );
	}

	static int ParseTerminalIndex( string name ) {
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

	LoreEntry CurrentEntry() {
		var index = TerminalIndex >= 0 ? TerminalIndex % Archives.Length : ParseTerminalIndex( GameObject.Name );
		return Archives[index];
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

		if ( isLocal ) {
			HaloTerminalHud.Show( Scene, entry.Code, entry.Header, entry.Excerpt, entry.Corrupted );
		}

		// Cycle to next archive log if the player accesses the same terminal repeatedly.
		if ( _accessed )
			TerminalIndex = (Math.Max( 0, TerminalIndex ) + 1) % Archives.Length;
		_accessed = true;

		return true;
	}

	public IPressable.Tooltip? GetTooltip( IPressable.Event e ) =>
		new IPressable.Tooltip( "Access Terminal", "terminal", _accessed ? "Read next log" : "Forerunner Archive" ) { Enabled = CanPress( e ) };
}

// Displays a brief, clean Forerunner terminal notification (also mirrors into Sandbox's Notices HUD when running in Sandbox).
public sealed class HaloTerminalHud : PanelComponent {
	Panel _card;
	Label _codeLabel;
	Label _headerLabel;
	Label _bodyLabel;
	RealTimeUntil _hideAt;
	bool _visible;

	public static void Show( Scene scene, string code, string header, string excerpt, bool corrupted ) {
		if ( scene is null || Application.IsHeadless ) return;

		TrySandboxNotice( $"{code}: {header}", corrupted );

		var hud = scene.GetAllComponents<HaloTerminalHud>().FirstOrDefault();
		if ( !hud.IsValid() ) {
			var go = scene.CreateLocalObject( "halo3_terminal_hud" );
			go.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.Hidden;
			go.AddComponent<ScreenPanel>();
			hud = go.AddComponent<HaloTerminalHud>();
		}

		hud.Display( code, header, excerpt, corrupted, seconds: 7.5f );
	}

	static void TrySandboxNotice( string text, bool corrupted ) {
		try {
			var noticesType = AppDomain.CurrentDomain.GetAssemblies()
				.Select( a => a.GetType( "Sandbox.UI.Notices", throwOnError: false ) )
				.FirstOrDefault( t => t is not null );
			var method = noticesType?.GetMethod( "AddNotice", BindingFlags.Public | BindingFlags.Static, null, [typeof( string ), typeof( Color ), typeof( string ), typeof( float )], null );
			var accent = corrupted ? new Color( 1.0f, 0.3f, 0.22f ) : new Color( 0.3f, 0.85f, 1.0f );
			method?.Invoke( null, ["terminal", accent, text, 5.5f] );
		}
		catch {
			// Outside Sandbox or Notices signature changed: the Forerunner card below still shows cleanly.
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

	void Display( string code, string header, string excerpt, bool corrupted, float seconds ) {
		BuildLayout();
		if ( _card is null ) return;

		var accent = corrupted ? new Color( 1.0f, 0.3f, 0.2f ) : new Color( 0.32f, 0.86f, 1.0f );
		_card.Style.BorderTopColor = accent;
		_card.Style.BorderBottomColor = accent;
		_card.Style.BorderLeftColor = accent;
		_card.Style.BackgroundColor = corrupted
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

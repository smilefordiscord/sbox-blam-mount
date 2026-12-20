using Blam.Halo3.Tags;

namespace Sandbox.Mounting.Blam.Halo3;

// Evaluates object-function-driven ShaderOverlays (e.g. Energy Sword blade_activate, weapon_battery_empty, stowed;
// weapon heat/charge glow) on per-instance copies of halo3_shader materials, matching Halo 2's ShaderFunctions.
sealed class Halo3ShaderFunctions
{
	sealed record DrivenOverlay( int Type, string Input, string Range, float Period, Halo3Function Function );
	sealed record DrivenGroup( string Parameter, int Components, Vector4 Base, DrivenOverlay[] Overlays );

	// Driven groups by material, each with the game whose mount made the material.
	static readonly Dictionary<Material, (string Game, DrivenGroup[] Groups)> Templates = new();
	static int _copyCounter;

	public static void Register( string game, Material material, ShaderTag tag )
	{
		if ( material is null || tag?.Overlays is not { Count: > 0 } overlays ) return;

		var byParam = new Dictionary<string, (int Components, Vector4 Base, List<DrivenOverlay> List)>( StringComparer.Ordinal );
		var hasObjectInput = false;

		foreach ( var overlay in overlays )
		{
			if ( overlay.Type == 7 || string.IsNullOrEmpty( overlay.Target ) ) continue;
			var isObjectDriven = !string.IsNullOrEmpty( overlay.Input );
			// Include CPU time-driven transform overlays too so per-instance copies (like energy_blade.rmsh's
			// height_map scroll) keep animating independently of the shared template material.
			var isCpuTimeTransform = !isObjectDriven && overlay.Type is >= 2 and <= 6 && overlay.Period > 0
				&& !(overlay.Type is 5 or 6 && overlay.TimeWave?.Ramp is { } ramp && ramp.To != ramp.From);
			if ( !isObjectDriven && !isCpuTimeTransform ) continue;

			var func = new Halo3Function( overlay.Function );
			if ( func.IsEmpty ) continue;

			string param = null;
			int components = 4;
			Vector4 baseVal = Vector4.Zero;

			if ( overlay.Type is 0 or 1 or 8 )
			{
				foreach ( var (real, p, comp) in Halo3Materials.Reals )
				{
					if ( real != overlay.Target ) continue;
					param = p;
					components = comp;
					break;
				}
				if ( param is null ) continue;
				if ( tag.Real( overlay.Target ) is { } r )
					baseVal = new Vector4( r.X, r.Y, r.Z, r.W );
			}
			else if ( overlay.Type is >= 2 and <= 6 )
			{
				var slot = Halo3Materials.TextureSlot( overlay.Target );
				if ( slot is null ) continue;
				param = $"g_v{slot}Xform";
				components = 4;
				var tex = tag.Texture( overlay.Target );
				baseVal = tex is not null
					? new Vector4( tex.Transform.X, tex.Transform.Y, tex.Transform.Z, tex.Transform.W )
					: new Vector4( 1, 1, 0, 0 );
			}
			else
			{
				continue;
			}

			if ( isObjectDriven ) hasObjectInput = true;
			if ( !byParam.TryGetValue( param, out var entry ) )
				byParam[param] = entry = (components, baseVal, new List<DrivenOverlay>());
			entry.List.Add( new DrivenOverlay( overlay.Type, overlay.Input ?? "", overlay.Range ?? "", overlay.Period, func ) );
		}

		if ( !hasObjectInput || byParam.Count == 0 ) return;

		var groups = new DrivenGroup[byParam.Count];
		var idx = 0;
		foreach ( var (param, (comp, baseVal, list)) in byParam )
			groups[idx++] = new DrivenGroup( param, comp, baseVal, list.ToArray() );

		lock ( Templates )
			Templates[material] = (game, groups);
	}

	// Forgets one game's templates (its mount's shutdown).
	public static void Clear( string game )
	{
		lock ( Templates )
			foreach ( var material in Templates.Where( t => t.Value.Game == game ).Select( t => t.Key ).ToList() )
				Templates.Remove( material );
	}

	sealed class SlotBinding
	{
		public readonly int Slot;
		public readonly Material Copy;
		public readonly DrivenGroup[] Groups;
		public readonly Vector4[] LastValues;
		public bool Primed;

		public SlotBinding( int slot, Material copy, DrivenGroup[] groups )
		{
			Slot = slot;
			Copy = copy;
			Groups = groups;
			LastValues = new Vector4[groups.Length];
		}
	}

	readonly ModelRenderer _renderer;
	readonly List<SlotBinding> _bindings = new();

	public bool HasBindings => _bindings.Count > 0;
	public ModelRenderer Renderer => _renderer;

	public Halo3ShaderFunctions( ModelRenderer renderer )
	{
		_renderer = renderer;
		if ( !renderer.IsValid() ) return;

		lock ( Templates )
		{
			if ( Templates.Count == 0 ) return;
			for ( var i = 0; i < renderer.Materials.Count; i++ )
			{
				var original = renderer.Materials.GetOriginal( i );
				if ( original is null || !Templates.TryGetValue( original, out var template ) ) continue;
				var groups = template.Groups;
				var id = System.Threading.Interlocked.Increment( ref _copyCounter );
				var copy = Halo3MaterialParams.CreateCopy( original, original.Name.Replace( ".vmat", $"_fn{id}.vmat" ) );
				if ( copy is null ) continue;
				Halo3MaterialParams.Commit( copy );
				renderer.Materials.SetOverride( i, copy );
				_bindings.Add( new SlotBinding( i, copy, groups ) );
			}
		}
	}

	public void Update( Func<string, float> evaluate, float time )
	{
		if ( _bindings.Count == 0 || !_renderer.IsValid() ) return;

		Span<float> buf1 = stackalloc float[1];
		Span<float> buf3 = stackalloc float[3];

		for ( var b = 0; b < _bindings.Count; b++ )
		{
			var binding = _bindings[b];
			var dirty = false;

			for ( var g = 0; g < binding.Groups.Length; g++ )
			{
				var group = binding.Groups[g];
				var value = group.Base;

				for ( var o = 0; o < group.Overlays.Length; o++ )
				{
					var ov = group.Overlays[o];
					float x;
					if ( !string.IsNullOrEmpty( ov.Input ) )
					{
						x = Math.Clamp( evaluate( ov.Input ), 0f, 1f );
					}
					else if ( ov.Period > 0 )
					{
						var phase = time / ov.Period;
						x = phase - MathF.Floor( phase );
					}
					else
					{
						x = 0f;
					}
					var y = !string.IsNullOrEmpty( ov.Range ) ? Math.Clamp( evaluate( ov.Range ), 0f, 1f ) : 0f;

					switch ( ov.Type )
					{
						case 0:
							value.x = ov.Function.Evaluate( x, y );
							break;
						case 1:
						{
							var c = Halo3Function.ToVector( ov.Function.ColorAt( ov.Function.Evaluate( x, y ) ) );
							value.x = c.X;
							value.y = c.Y;
							value.z = c.Z;
							break;
						}
						case 2:
						{
							var s = ov.Function.Evaluate( x, y );
							value.x = value.y = s;
							break;
						}
						case 3:
							value.x = ov.Function.Evaluate( x, y );
							break;
						case 4:
							value.y = ov.Function.Evaluate( x, y );
							break;
						case 5:
							value.z = ov.Function.Evaluate( x, y );
							break;
						case 6:
							value.w = ov.Function.Evaluate( x, y );
							break;
						case 8:
							value.w = ov.Function.Evaluate( x, y );
							break;
					}
				}

				if ( binding.Primed && (value - binding.LastValues[g]).LengthSquared <= 1e-8f ) continue;
				binding.LastValues[g] = value;

				bool wrote;
				if ( group.Components == 1 )
				{
					buf1[0] = value.x;
					wrote = Halo3MaterialParams.Write( binding.Copy, group.Parameter, buf1 );
				}
				else if ( group.Components == 3 )
				{
					buf3[0] = value.x;
					buf3[1] = value.y;
					buf3[2] = value.z;
					wrote = Halo3MaterialParams.Write( binding.Copy, group.Parameter, buf3 );
				}
				else
				{
					wrote = Halo3MaterialParams.Write( binding.Copy, group.Parameter, value );
				}
				if ( wrote ) dirty = true;
			}

			binding.Primed = true;
			if ( dirty ) Halo3MaterialParams.Upload( binding.Copy );
		}
	}

	public void Dispose()
	{
		if ( _renderer.IsValid() )
		{
			foreach ( var b in _bindings )
				_renderer.Materials.SetOverride( b.Slot, null );
		}
		_bindings.Clear();
	}
}

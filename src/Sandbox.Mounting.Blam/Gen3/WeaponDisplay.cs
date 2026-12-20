using Blam.Gen3;
using Blam.Gen3.Tags;

namespace Sandbox.Mounting.Blam.Gen3;

// Frame selectors on the AR and BR are shader overlays, separate from the HUD.
// Cache one immutable copy per selected image so two renderers can show different counts.
sealed class WeaponDisplay
{
	sealed class Selector( string input, TagEntry bitmap, int count )
	{
		readonly Material[] _frames = new Material[count];

		public int Frame( int loaded, float yaw, int tetherDistance, int tetherState ) => input switch {
			"primary_ammunition_ones" => loaded % 10,
			"primary_ammunition_tens" => loaded / 10 % 10,
			"tether_distance_ones" => tetherDistance % 10,
			"tether_distance_tens" => tetherDistance / 10 % 10,
			"tether_distance_hundreds" => tetherDistance / 100 % 10,
			"tether_state" => Math.Clamp( tetherState, 0, _frames.Length - 1 ),
			_ => (int)MathF.Round( (360 - yaw) / 360 * _frames.Length ) % _frames.Length
		};

		public Material Resolve( Material original, int frame )
		{
			if ( frame <= 0 || frame >= _frames.Length ) return null;
			if ( _frames[frame] is { } existing ) return existing;
			var texture = Gen3Textures.Load( bitmap, frame );
			if ( texture is null || texture.IsError ) return null;
			var copy = Gen3MaterialParams.CreateCopy( original, original.Name.Replace( ".vmat", $"_display{frame}.vmat" ) );
			if ( copy is null ) return null;
			copy.SetSlotTexture( "SelfIllumMap", texture, ShaderBitmaps.IsSrgb( bitmap, frame ) );
			Gen3MaterialParams.Commit( copy );
			return _frames[frame] = copy;
		}
	}

	// Selectors by material, each with the game whose mount made the material.
	static readonly Dictionary<Material, (string Game, Selector Selector)> Selectors = new();

	public static bool Register( string game, Material material, ShaderTexture texture, ShaderTag tag )
	{
		foreach ( var overlay in tag?.Overlays ?? [] )
		{
			if ( overlay.Type != 7 || overlay.Target != texture.Name ||
				overlay.Input is not ("primary_ammunition_ones" or "primary_ammunition_tens" or "compass"
					or "tether_distance_ones" or "tether_distance_tens" or "tether_distance_hundreds" or "tether_state") ) continue;
			var count = new BitmapTag( texture.Bitmap ).Images.Count;
			if ( count == 0 ) continue;
			lock ( Selectors ) Selectors[material] = (game, new( overlay.Input, texture.Bitmap, count ));
			return true;
		}
		return false;
	}

	// Forgets one game's selectors (its mount's shutdown).
	public static void Clear( string game )
	{
		lock ( Selectors )
			foreach ( var material in Selectors.Where( s => s.Value.Game == game ).Select( s => s.Key ).ToList() )
				Selectors.Remove( material );
	}

	sealed class Binding( int slot, Material original, Selector selector )
	{
		int _frame;
		public void Update( ModelRenderer renderer, int loaded, float yaw, int tetherDistance, int tetherState )
		{
			var frame = selector.Frame( loaded, yaw, tetherDistance, tetherState );
			if ( _frame == frame ) return;
			renderer.Materials.SetOverride( slot, selector.Resolve( original, frame ) );
			_frame = frame;
		}
	}

	readonly ModelRenderer _renderer;
	readonly List<Binding> _bindings = new();

	public WeaponDisplay( ModelRenderer renderer )
	{
		_renderer = renderer;
		lock ( Selectors )
			for ( int i = 0; i < renderer.Materials.Count; i++ )
			{
				var original = renderer.Materials.GetOriginal( i );
				if ( original is not null && Selectors.TryGetValue( original, out var selector ) )
					_bindings.Add( new( i, original, selector.Selector ) );
			}
	}

	public void Update( int loaded, float yaw, int tetherDistance = 0, int tetherState = 0 )
	{
		foreach ( var binding in _bindings ) binding.Update( _renderer, loaded, yaw, tetherDistance, tetherState );
	}
}

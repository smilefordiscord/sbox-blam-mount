using System.Text;

namespace Sandbox.Mounting.Blam;

// A game's animations as JSON text resources with their decoded frames, for games that pose bones themselves: a graph document (bones and the animations without frames) and one per animation.
// Only the names are registered when mounting; a graph's source (what the game decodes from) is read once, from the map copy kept for it, when one of its documents loads.
abstract class AnimationDocuments<TMount, TSource> where TMount : MccMount where TSource : class
{
	readonly Dictionary<string, (string MapPath, uint Id, long Rank, string[] Animations)> _graphs = new( StringComparer.OrdinalIgnoreCase );
	readonly Dictionary<(string MapPath, uint Id), TSource> _sources = new();

	// The graph and animation documents of the graph read from a tag.
	protected abstract TSource Read( TMount mount, string mapPath, uint id );
	protected abstract byte[] Graph( TSource source );

	// One animation's document; null when the source has no such animation.
	protected abstract byte[] Animation( TSource source, int index );

	// Keeps a map's copy of a graph unless one ranked as high or higher is kept already; animations lists the animations' resource names, null or throwing for none.
	protected void Offer( string graphResource, string mapPath, uint id, long rank, Func<string[]> animations )
	{
		if ( _graphs.TryGetValue( graphResource, out var kept ) && rank <= kept.Rank )
			return;

		try
		{
			if ( animations() is { } names )
				_graphs[graphResource] = (mapPath, id, rank, names);
		}
		catch ( Exception )
		{
			// A graph that doesn't read gets no documents.
		}
	}

	public void Register( MountContext context )
	{
		foreach ( var (path, (mapPath, id, _, animations)) in _graphs )
		{
			context.Add( ResourceType.Text, path, new GraphLoader( this, mapPath, id ) );
			for ( var i = 0; i < animations.Length; i++ )
				context.Add( ResourceType.Text, animations[i], new AnimationLoader( this, mapPath, id, i ) );
		}
	}

	TSource Source( TMount mount, string mapPath, uint id )
	{
		lock ( _sources )
		{
			if ( !_sources.TryGetValue( (mapPath, id), out var source ) )
				_sources[(mapPath, id)] = source = Read( mount, mapPath, id );

			return source;
		}
	}

	sealed class GraphLoader( AnimationDocuments<TMount, TSource> documents, string mapPath, uint id ) : MccLoader<TMount>
	{
		protected override object Load() => documents.Source( Host, mapPath, id ) is { } source ? Encoding.UTF8.GetString( documents.Graph( source ) ) : null;
	}

	sealed class AnimationLoader( AnimationDocuments<TMount, TSource> documents, string mapPath, uint id, int index ) : MccLoader<TMount>
	{
		protected override object Load()
		{
			try
			{
				if ( documents.Source( Host, mapPath, id ) is not { } source )
					return null;

				lock ( source )
					return documents.Animation( source, index ) is { } json ? Encoding.UTF8.GetString( json ) : null;
			}
			catch ( Exception e )
			{
				Host.Logger.Warning( $"{Path}: {e.Message}" );
				return null;
			}
		}
	}
}

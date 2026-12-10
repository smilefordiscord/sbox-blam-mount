using System.Buffers.Binary;
using System.Collections;
using System.Collections.Concurrent;
using System.IO.Hashing;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;

namespace Blam.Tests.Support;

// Hashes what a reader returns by walking its public fields and properties, so a change in any decoded value changes the hash.
// Floats hash by their bits, unordered collections by their sorted element hashes, and handles to files and caches are skipped.
public sealed class StableHasher
{
	readonly XxHash3 _hash = new();
	readonly Dictionary<object, int> _seen = new( ReferenceEqualityComparer.Instance );
	int _nodes;

	// Values past this many nodes in one root are cut off, which keeps a self-similar graph from running away.
	const int NodeBudget = 50_000_000;
	const int MaxDepth = 48;

	static readonly ConcurrentDictionary<Type, Member[]> Members = new();

	sealed record Member( string Name, Func<object, object> Get );

	public static ulong Hash( object value )
	{
		var hasher = new StableHasher();
		hasher.Add( value );
		return hasher.Digest;
	}

	public static ulong HashBytes( ReadOnlySpan<byte> bytes ) => XxHash3.HashToUInt64( bytes );

	public static ulong HashShorts( ReadOnlySpan<short> samples ) => XxHash3.HashToUInt64( System.Runtime.InteropServices.MemoryMarshal.AsBytes( samples ) );

	public ulong Digest => _hash.GetCurrentHashAsUInt64();

	public void Add( object value ) => Write( value, 0 );

	public void AddRaw( ReadOnlySpan<byte> bytes ) => _hash.Append( bytes );

	public void AddRaw( ulong value )
	{
		Span<byte> b = stackalloc byte[8];
		BinaryPrimitives.WriteUInt64LittleEndian( b, value );
		_hash.Append( b );
	}

	void Tag( byte tag ) => _hash.Append( [tag] );

	void Text( string s )
	{
		var bytes = Encoding.UTF8.GetBytes( s );
		AddRaw( (ulong)bytes.Length );
		_hash.Append( bytes );
	}

	void Write( object value, int depth )
	{
		if ( ++_nodes > NodeBudget )
			return;

		if ( value is null )
		{
			Tag( 0 );
			return;
		}

		var type = value.GetType();
		switch ( value )
		{
			case bool b: Tag( 1 ); AddRaw( b ? 1UL : 0 ); return;
			case byte v: Tag( 2 ); AddRaw( v ); return;
			case sbyte v: Tag( 2 ); AddRaw( (ulong)(long)v ); return;
			case short v: Tag( 2 ); AddRaw( (ulong)(long)v ); return;
			case ushort v: Tag( 2 ); AddRaw( v ); return;
			case int v: Tag( 2 ); AddRaw( (ulong)(long)v ); return;
			case uint v: Tag( 2 ); AddRaw( v ); return;
			case long v: Tag( 2 ); AddRaw( (ulong)v ); return;
			case ulong v: Tag( 2 ); AddRaw( v ); return;
			case char v: Tag( 2 ); AddRaw( v ); return;
			case float v: Tag( 3 ); AddRaw( BitConverter.SingleToUInt32Bits( v ) ); return;
			case double v: Tag( 3 ); AddRaw( BitConverter.DoubleToUInt64Bits( v ) ); return;
			case Half v: Tag( 3 ); AddRaw( BitConverter.HalfToUInt16Bits( v ) ); return;
			case decimal v: Tag( 3 ); Text( v.ToString( System.Globalization.CultureInfo.InvariantCulture ) ); return;
			case string s: Tag( 4 ); Text( s ); return;
			case Enum e: Tag( 2 ); AddRaw( System.Convert.ToUInt64( e, System.Globalization.CultureInfo.InvariantCulture ) ); return;
			case byte[] bytes: Tag( 5 ); AddRaw( (ulong)bytes.Length ); _hash.Append( bytes ); return;
			case short[] shorts: Tag( 5 ); AddRaw( (ulong)shorts.Length ); _hash.Append( System.Runtime.InteropServices.MemoryMarshal.AsBytes( shorts.AsSpan() ) ); return;
			case ushort[] ushorts: Tag( 5 ); AddRaw( (ulong)ushorts.Length ); _hash.Append( System.Runtime.InteropServices.MemoryMarshal.AsBytes( ushorts.AsSpan() ) ); return;
			case ReadOnlyMemory<byte> rom: Tag( 5 ); AddRaw( (ulong)rom.Length ); _hash.Append( rom.Span ); return;
			case Memory<byte> mem: Tag( 5 ); AddRaw( (ulong)mem.Length ); _hash.Append( mem.Span ); return;
		}

		// Arrays of numbers and vectors hash as their bytes, which is the same as hashing each value's bits and much faster.
		if ( value is Array array && array.Rank == 1 && IsBlittable( type.GetElementType() ) )
		{
			Tag( 5 );
			AddRaw( (ulong)array.Length );
			AddRaw( System.Runtime.InteropServices.MemoryMarshal.CreateReadOnlySpan( ref System.Runtime.InteropServices.MemoryMarshal.GetArrayDataReference( array ), array.Length * System.Runtime.InteropServices.Marshal.SizeOf( type.GetElementType() ) ) );
			return;
		}

		if ( Skipped( type ) )
		{
			Tag( 6 );
			return;
		}

		if ( Leaf( value ) is { } leaf )
		{
			Tag( 7 );
			Text( leaf );
			return;
		}

		if ( depth > MaxDepth )
		{
			Tag( 8 );
			return;
		}

		if ( !type.IsValueType )
		{
			if ( _seen.TryGetValue( value, out var ordinal ) )
			{
				Tag( 9 );
				AddRaw( (ulong)ordinal );
				return;
			}
			_seen[value] = _seen.Count;
		}

		if ( IsDictionary( type ) )
		{
			Tag( 10 );
			Unordered( ((IEnumerable)value).Cast<object>(), depth );
			return;
		}

		if ( IsSet( type ) )
		{
			Tag( 11 );
			Unordered( ((IEnumerable)value).Cast<object>(), depth );
			return;
		}

		if ( value is IEnumerable sequence )
		{
			Tag( 12 );
			var count = 0UL;
			foreach ( var item in sequence )
			{
				Write( item, depth + 1 );
				count++;
				if ( _nodes > NodeBudget )
					break;
			}
			AddRaw( count );
			return;
		}

		Tag( 13 );
		foreach ( var member in MembersOf( type ) )
		{
			object item;
			try
			{
				item = member.Get( value );
			}
			catch ( Exception e )
			{
				Tag( 14 );
				Text( (e is TargetInvocationException { InnerException: { } inner } ? inner : e).GetType().Name );
				continue;
			}
			Write( item, depth + 1 );
		}
	}

	// Elements of an unordered collection, each hashed alone and then in order of their hashes.
	void Unordered( IEnumerable<object> items, int depth )
	{
		var hashes = new List<ulong>();
		foreach ( var item in items )
		{
			var inner = new StableHasher();
			inner._nodes = _nodes;
			inner.Write( item, depth + 1 );
			_nodes = inner._nodes;
			hashes.Add( inner.Digest );
		}
		hashes.Sort();
		AddRaw( (ulong)hashes.Count );
		foreach ( var h in hashes )
			AddRaw( h );
	}

	static bool IsBlittable( Type element ) => element.IsPrimitive && element != typeof( bool ) && element != typeof( char ) && element != typeof( IntPtr ) && element != typeof( UIntPtr )
		|| element.Namespace == "System.Numerics" && element.IsValueType && !element.IsGenericType;

	static bool IsDictionary( Type type ) => typeof( IDictionary ).IsAssignableFrom( type ) || type.GetInterfaces().Any( i => i.IsGenericType && (i.GetGenericTypeDefinition() == typeof( IDictionary<,> ) || i.GetGenericTypeDefinition() == typeof( IReadOnlyDictionary<,> )) );

	static bool IsSet( Type type ) => type.GetInterfaces().Any( i => i.IsGenericType && (i.GetGenericTypeDefinition() == typeof( ISet<> ) || i.GetGenericTypeDefinition() == typeof( IReadOnlySet<> )) );

	// Open files, caches and runtime machinery: not part of a decoded result.
	static bool Skipped( Type type ) =>
		typeof( IDisposable ).IsAssignableFrom( type ) && !typeof( IEnumerable ).IsAssignableFrom( type )
		|| typeof( Delegate ).IsAssignableFrom( type )
		|| typeof( MemberInfo ).IsAssignableFrom( type )
		|| typeof( Task ).IsAssignableFrom( type )
		|| type.IsPointer || type == typeof( IntPtr ) || type == typeof( UIntPtr )
		|| type.IsGenericType && type.GetGenericTypeDefinition() == typeof( Lazy<> )
		|| type.Name is "CacheFile" or "ResourceGestalt" or "MemoryRegion" or "MappedFile" or "RawFile" or "TextureFile" or "SoundBanks" or "SoundGestalt" or "SoundGestaltTag";

	// Values that stand for something else: a tag by its name, a view into a cache by its offset.
	static string Leaf( object value )
	{
		var type = value.GetType();
		if ( type.Name == "TagEntry" && type.Namespace is "Blam.Halo1" or "Blam.Halo2" or "Blam.Halo3" )
		{
			var path = type.GetProperty( "Path" )?.GetValue( value );
			var cls = type.GetProperty( "Class" )?.GetValue( value );
			return $"{path}.{cls}";
		}
		if ( type.Name == "TagView" && type.Namespace == "Blam.Halo3" )
			return $"@{type.GetProperty( "Offset" )?.GetValue( value )}";
		if ( type.FullName == "Blam.TagClass" )
			return value.ToString();
		return null;
	}

	// Public instance fields and parameterless properties, by name.
	static Member[] MembersOf( Type type ) => Members.GetOrAdd( type, t =>
	{
		var members = new List<Member>();
		foreach ( var field in t.GetFields( BindingFlags.Public | BindingFlags.Instance ) )
			members.Add( new Member( field.Name, field.GetValue ) );
		foreach ( var property in t.GetProperties( BindingFlags.Public | BindingFlags.Instance ) )
		{
			if ( property.GetIndexParameters().Length > 0 || property.GetMethod is not { IsPublic: true } )
				continue;
			// Compiler-made members of records and the like.
			if ( property.Name == "EqualityContract" || property.GetCustomAttribute<CompilerGeneratedAttribute>() is not null && property.Name.Contains( '<' ) )
				continue;
			if ( property.PropertyType.IsByRefLike )
				continue;
			members.Add( new Member( property.Name, property.GetValue ) );
		}
		return members.OrderBy( m => m.Name, StringComparer.Ordinal ).ToArray();
	} );
}

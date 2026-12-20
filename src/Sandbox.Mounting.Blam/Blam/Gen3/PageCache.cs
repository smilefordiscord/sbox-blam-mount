using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using Blam.IO;

namespace Blam.Gen3;

// Keeps the inflated pages of the stores sharing it under a byte budget by dropping the least recently read, which inflate again when next read.
internal sealed class PageCache
{
	public const long DefaultBudget = 1536L << 20;

	// Every Gen3 mount's store shares this one, since the temp folder and RAM they fill are shared too.
	public static PageCache Shared { get; } = new( DefaultBudget );

	// How far under the budget a trim goes, so trims come in batches.
	const int Hysteresis = 8;

	// Scratch files past the budget by this much ask for a background GC, so dropped pages nothing holds get collected.
	const long CollectSlack = 512L << 20;
	static readonly long CollectInterval = 30 * Stopwatch.Frequency;

	readonly HashSet<Entry> _resident = new();
	long _budget;
	long _bytes;
	long _evictions;
	long _lastCollect;

	public PageCache( long budget ) => _budget = Math.Max( 0, budget );

	public long Budget
	{
		get => Interlocked.Read( ref _budget );
		set
		{
			Interlocked.Exchange( ref _budget, Math.Max( 0, value ) );
			Trim();
		}
	}

	// Bytes of pages held now, and how many pages have been dropped.
	public long Bytes => Interlocked.Read( ref _bytes );
	public long Evictions => Interlocked.Read( ref _evictions );

	// A page the cache holds until it's the least recently read past the budget.
	internal sealed class Entry( int size )
	{
		public readonly int Size = size;
		public long LastUse;
		object _memory;
		WeakReference<object> _weak;
		(ScratchMemory Owner, long Id) _restore;

		// The page if it's held, marking it read.
		public bool TryGet( out ReadOnlyMemory<byte> memory )
		{
			var held = Volatile.Read( ref _memory );
			if ( held is null )
			{
				memory = default;
				return false;
			}
			LastUse = Stopwatch.GetTimestamp();
			memory = AsMemory( held );
			return true;
		}

		// Holds a dropped page again if something else kept it alive or its collected range is still intact; under the entry's lock.
		public bool TryRevive( out ReadOnlyMemory<byte> memory )
		{
			object held = null;
			if ( _weak is null || !_weak.TryGetTarget( out held ) )
				held = _restore.Owner?.TryRestore( _restore.Id );
			if ( held is null )
			{
				memory = default;
				return false;
			}
			if ( held is ScratchMemory.Block block )
				_weak.SetTarget( block );
			Hold( held );
			memory = AsMemory( held );
			return true;
		}

		// Holds a freshly inflated page; under the entry's lock.
		public void Hold( ReadOnlyMemory<byte> memory )
		{
			object held = System.Runtime.InteropServices.MemoryMarshal.TryGetMemoryManager( memory, out ScratchMemory.Block block ) ? block
				: System.Runtime.InteropServices.MemoryMarshal.TryGetArray( memory, out var array ) ? array.Array
				: throw new ArgumentException( "Pages are scratch blocks or whole arrays" );
			_weak = new WeakReference<object>( held );
			_restore = held is ScratchMemory.Block b ? (b.Owner, b.Id) : default;
			Hold( held );
		}

		void Hold( object held )
		{
			LastUse = Stopwatch.GetTimestamp();
			Volatile.Write( ref _memory, held );
		}

		public void Drop() => Volatile.Write( ref _memory, null );

		static ReadOnlyMemory<byte> AsMemory( object held ) => held is ScratchMemory.Block block ? block.Memory : (byte[])held;
	}

	// Counts a page the entry now holds.
	public void Add( Entry entry )
	{
		lock ( _resident )
		{
			if ( _resident.Add( entry ) )
				_bytes += entry.Size;
		}
	}

	// Forgets pages whose store is clearing them.
	public void Remove( IEnumerable<Entry> entries )
	{
		lock ( _resident )
		{
			foreach ( var entry in entries )
			{
				if ( _resident.Remove( entry ) )
					_bytes -= entry.Size;
				entry.Drop();
			}
		}
	}

	// Drops the least recently read pages while over the budget.
	public void Trim()
	{
		var budget = Budget;
		if ( Bytes <= budget )
			return;

		lock ( _resident )
		{
			if ( _bytes <= budget )
				return;
			var target = budget - budget / Hysteresis;
			foreach ( var entry in _resident.OrderBy( e => e.LastUse ).ToList() )
			{
				if ( _bytes <= target )
					break;
				_resident.Remove( entry );
				_bytes -= entry.Size;
				entry.Drop();
				_evictions++;
			}
		}

		// Dropped pages only leave the temp files once collected, and off-heap memory doesn't hurry the GC.
		var now = Stopwatch.GetTimestamp();
		var last = Interlocked.Read( ref _lastCollect );
		if ( ScratchMemory.ProcessFileBytes > budget + CollectSlack && now - last > CollectInterval && Interlocked.CompareExchange( ref _lastCollect, now, last ) == last )
			GC.Collect( 2, GCCollectionMode.Forced, blocking: false );
	}
}

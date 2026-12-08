using System;
using System.Collections.Generic;

namespace Blam.HaloScript;

public enum ThreadKind { Startup, Dormant, Continuous }

// The value of a sleeping static script, filled in when its iterator finishes.
public sealed class Result<T>
{
	public T Value;
}

// Base of a translated scenario: the 30 Hz tick scheduler that runs its script threads in the scenario's script order.
public abstract class LevelScript
{
	// Yielded to sleep until woken, which nothing does.
	public const int SleepForever = int.MaxValue;

	sealed class Thread
	{
		public string Name;
		public ThreadKind Kind;
		public Func<IEnumerable<int>> Body;
		public IEnumerator<int> Run;
		public bool Asleep;
		public bool Done;
		public int WakeTick;
	}

	const int MaxStepsPerTick = 20000;

	readonly List<Thread> _threads = new();
	readonly System.Random _random;
	bool _started;
	Thread _current;

	protected IHaloScriptHost Host { get; }

	// Ticks run so far; the first tick is 1.
	public int Tick { get; private set; }

	public string CurrentThread => _current?.Name;

	protected LevelScript( IHaloScriptHost host, int seed )
	{
		Host = host;
		_random = new System.Random( seed );
	}

	protected virtual void InitializeGlobals()
	{
	}

	protected void Startup( Func<IEnumerable<int>> body ) => Add( body, ThreadKind.Startup );
	protected void Dormant( Func<IEnumerable<int>> body ) => Add( body, ThreadKind.Dormant );
	protected void Continuous( Func<IEnumerable<int>> body ) => Add( body, ThreadKind.Continuous );

	void Add( Func<IEnumerable<int>> body, ThreadKind kind ) => _threads.Add( new Thread
	{
		Name = body.Method.Name,
		Kind = kind,
		Body = body,
		Asleep = kind == ThreadKind.Dormant,
	} );

	// Wakes a dormant thread that hasn't run yet: later in the order it runs this tick, earlier it runs next tick.
	protected void Wake( Func<IEnumerable<int>> body )
	{
		foreach ( var thread in _threads )
		{
			if ( thread.Body.Method == body.Method && thread.Asleep )
				WakeThread( thread );
		}
	}

	// mp_wake_script with a name that isn't a known dormant script, or any wake by name.
	protected void Wake( string name )
	{
		foreach ( var thread in _threads )
		{
			if ( string.Equals( thread.Name, name, StringComparison.OrdinalIgnoreCase ) && thread.Asleep )
				WakeThread( thread );
		}
	}

	void WakeThread( Thread thread )
	{
		thread.Asleep = false;
		thread.WakeTick = Tick;
		Host.ThreadWoken( thread.Name );
	}

	// Halo's random_range and real_random_range: [lower, upper).
	protected int RandomRange( int lower, int upper ) => upper > lower ? _random.Next( lower, upper ) : lower;

	protected float RealRandomRange( float lower, float upper ) => lower + (upper - lower) * _random.NextSingle();

	// begin_random's order.
	protected int[] Shuffle( int count )
	{
		var order = new int[count];
		for ( var i = 0; i < count; i++ )
			order[i] = i;
		_random.Shuffle( order );
		return order;
	}

	// Runs one 30 Hz tick: every awake thread whose sleep is over, in order.
	public void Update()
	{
		if ( !_started )
		{
			_started = true;
			try
			{
				InitializeGlobals();
			}
			catch ( Exception e )
			{
				Host.ThreadFailed( "(globals)", e );
			}
		}

		Tick++;
		Host.BeginTick( Tick );
		for ( var i = 0; i < _threads.Count; i++ )
		{
			var thread = _threads[i];
			if ( thread.Done || thread.Asleep || Tick < thread.WakeTick )
				continue;

			_current = thread;
			try
			{
				Step( thread );
			}
			catch ( Exception e )
			{
				thread.Done = true;
				Host.ThreadFailed( thread.Name, e );
			}
			_current = null;
		}
	}

	void Step( Thread thread )
	{
		thread.Run ??= thread.Body().GetEnumerator();
		for ( var steps = 0; ; steps++ )
		{
			// A thread that keeps sleeping 0 waits for the next tick, as the interpreter's step budget made it.
			if ( steps > MaxStepsPerTick )
			{
				thread.WakeTick = Tick + 1;
				return;
			}

			if ( !thread.Run.MoveNext() )
			{
				thread.Run.Dispose();
				thread.Run = null;
				// A continuous script runs again next tick; the others are over.
				if ( thread.Kind == ThreadKind.Continuous )
					thread.WakeTick = Tick + 1;
				else
					thread.Done = true;
				return;
			}

			var ticks = thread.Run.Current;
			// sleep 0 doesn't wait.
			if ( ticks <= 0 )
				continue;
			thread.WakeTick = ticks == SleepForever ? int.MaxValue : Tick + ticks;
			return;
		}
	}
}

using System;
using System.Linq;
using System.Reflection;

namespace Sandbox.Mounting.Blam;

// What an engine hook reaches.
enum HookKind
{
	Field,
	Property,
	Method,
	EnumValue,
}

// One non-public s&box member the mount reaches by name, as data: EngineInternals binds it at run time and tools/EngineHookCheck checks it against the installed engine at build time.
// Types are full names (nested types with '+', generic arguments in brackets); Parameters is null for a field, property or enum value; Returns, when given, is the field, property or return type the mount relies on.
sealed record EngineHook( string Assembly, string Type, HookKind Kind, string Member, bool Static = false, string[] Parameters = null, string Returns = null, string Fallback = null )
{
	public override string ToString() => Kind == HookKind.Method ? $"{Type}.{Member}({string.Join( ", ", Parameters ?? [] )})" : $"{Type}.{Member}";

	// The member on the given type, or null when it isn't there or doesn't match.
	public MemberInfo Find( Type type )
	{
		if ( type is null )
			return null;

		var flags = BindingFlags.Public | BindingFlags.NonPublic | (Static ? BindingFlags.Static : BindingFlags.Instance);
		MemberInfo member;
		Type value;
		switch ( Kind )
		{
			case HookKind.EnumValue:
				return type.IsEnum ? type.GetField( Member, BindingFlags.Public | BindingFlags.Static ) : null;
			case HookKind.Field:
				var field = type.GetFields( flags ).FirstOrDefault( f => f.Name == Member );
				(member, value) = (field, field?.FieldType);
				break;
			case HookKind.Property:
				var property = type.GetProperties( flags ).FirstOrDefault( p => p.Name == Member && p.GetIndexParameters().Length == 0 );
				(member, value) = (property, property?.PropertyType);
				break;
			case HookKind.Method:
				var method = type.GetMethods( flags ).FirstOrDefault( m => m.Name == Member && !m.IsGenericMethodDefinition && m.GetParameters().Select( p => TypeName( p.ParameterType ) ).SequenceEqual( Parameters ?? [] ) );
				(member, value) = (method, method?.ReturnType);
				break;
			default:
				return null;
		}

		return member is not null && (Returns is null || TypeName( value ) == Returns) ? member : null;
	}

	// A type's name as hooks write it, the same for a run-time type and one read from metadata.
	public static string TypeName( Type type ) => type.IsGenericType && !type.IsGenericTypeDefinition
		? $"{type.GetGenericTypeDefinition().FullName}[{string.Join( ",", type.GetGenericArguments().Select( TypeName ) )}]"
		: type.FullName ?? type.Name;
}

// Every engine hook the mount uses.
static class EngineHooks
{
	const string Engine = "Sandbox.Engine";

	public static readonly EngineHook AllScenes = new( Engine, "Sandbox.Scene", HookKind.Property, "_all", Static: true,
		Fallback: "Halo scene features reach only game scenes (Scene.All), not editor ones" );

	public static readonly EngineHook SoundFromOgg = new( Engine, "Sandbox.SoundData", HookKind.Method, "FromOGG", Static: true, Parameters: ["System.Span`1[System.Byte]"], Returns: "Sandbox.SoundData",
		Fallback: "Halo 3 Vorbis sounds are silent" );
	public static readonly EngineHook SoundPcmData = new( Engine, "Sandbox.SoundData", HookKind.Property, "PCMData", Returns: "System.Byte[]", Fallback: SoundFromOgg.Fallback );
	public static readonly EngineHook SoundChannels = new( Engine, "Sandbox.SoundData", HookKind.Property, "Channels", Fallback: SoundFromOgg.Fallback );
	public static readonly EngineHook SoundBitsPerSample = new( Engine, "Sandbox.SoundData", HookKind.Property, "BitsPerSample", Fallback: SoundFromOgg.Fallback );

	public static readonly EngineHook OpusOpen = new( Engine, "NativeEngine.OpusDecoder", HookKind.Method, "Open", Static: true, Parameters: ["System.Int32", "System.Int32"], Returns: "NativeEngine.OpusDecoder",
		Fallback: "Halo 2 Opus sounds (most of them, all dialog) are silent" );
	public static readonly EngineHook OpusDecode = new( Engine, "NativeEngine.OpusDecoder", HookKind.Method, "Decode", Parameters: ["System.IntPtr", "System.Int32", "System.IntPtr", "System.Int32"], Returns: "System.Int32", Fallback: OpusOpen.Fallback );
	public static readonly EngineHook OpusClose = new( Engine, "NativeEngine.OpusDecoder", HookKind.Method, "Close", Parameters: [], Fallback: OpusOpen.Fallback );
	public static readonly EngineHook OpusPointer = new( Engine, "NativeEngine.OpusDecoder", HookKind.Field, "self", Returns: "System.IntPtr", Fallback: OpusOpen.Fallback );

	public static readonly EngineHook FileSystemInner = new( "Sandbox.Filesystem", "Sandbox.BaseFileSystem", HookKind.Field, "system", Returns: "Zio.IFileSystem",
		Fallback: "MCC's folder is found only when its file system reports a full path" );

	public static readonly EngineHook MountProjectFileSystem = new( "Sandbox.Mounting", "Sandbox.Mounting.BaseGameMount", HookKind.Property, "ProjectFileSystem", Returns: "Sandbox.BaseFileSystem",
		Fallback: "levels get no network visibility (its maps have no folder to go in)" );
	public static readonly EngineHook FileSystemMount = new( "Sandbox.Filesystem", "Sandbox.BaseFileSystem", HookKind.Method, "Mount", Parameters: ["Sandbox.BaseFileSystem"],
		Fallback: "levels get no network visibility (game scenes can't find its maps)" );

	public static readonly EngineHook MapInstanceLoadedMap = new( Engine, "Sandbox.MapInstance", HookKind.Field, "loadedMap", Returns: "Sandbox.SceneMap",
		Fallback: "network visibility maps load through MapInstance.MapName, with a warning each" );
	public static readonly EngineHook SceneMapVisibility = new( Engine, "Sandbox.SceneMap", HookKind.Property, "Visibility", Returns: "Sandbox.WorldVisibility",
		Fallback: "the log can't show a visibility map's cluster count" );
	public static readonly EngineHook VisibilityClusterCount = new( Engine, "Sandbox.WorldVisibility", HookKind.Property, "ClusterCount", Returns: "System.Int32", Fallback: SceneMapVisibility.Fallback );

	public static readonly EngineHook ModelBuilderAddMesh = new( Engine, "Sandbox.ModelBuilder", HookKind.Method, "AddMesh", Parameters: ["Sandbox.Mesh", "System.Int32", "System.UInt64"], Returns: "Sandbox.ModelBuilder",
		Fallback: "Halo CE meshes drawn at several LODs keep only their first" );
	public static readonly EngineHook ModelBuilderGroupChoice = new( Engine, "Sandbox.ModelBuilder", HookKind.Method, "EnsureGroupChoice", Parameters: ["System.String", "System.Int32"], Returns: "System.Int32", Fallback: ModelBuilderAddMesh.Fallback );

	public static readonly EngineHook CallbackBatchCurrent = new( Engine, "Sandbox.CallbackBatch", HookKind.Property, "Current", Static: true,
		Fallback: "Halo CE skies render without waiting for a scene load's callback batch" );

	public static readonly EngineHook SetSceneObjectFlag = new( Engine, "Sandbox.SceneObject+SceneObjectFlagAccessor", HookKind.Method, "SetFlag", Parameters: ["Sandbox.Rendering.SceneObjectFlags", "System.Boolean"],
		Fallback: "Halo 2 sky layers can be occlusion culled" );
	public static readonly EngineHook NoOcclusionCulling = new( Engine, "Sandbox.Rendering.SceneObjectFlags", HookKind.EnumValue, "NoOcclusionCulling", Fallback: SetSceneObjectFlag.Fallback );

	public static readonly EngineHook CameraPostProcess = new( Engine, "Sandbox.CameraComponent", HookKind.Property, "PostProcess", Returns: "Sandbox.PostProcessLayers",
		Fallback: "Halo 3's per-object motion blur gets no object motion" );
	public static readonly EngineHook LastLayerReadsMotion = new( Engine, "Sandbox.PostProcessLayers", HookKind.Method, "LastLayerReadsMotion", Parameters: [], Fallback: CameraPostProcess.Fallback );

	public static readonly EngineHook SceneObjectAttributes = new( Engine, "Sandbox.SceneObject", HookKind.Field, "_attributes", Returns: "Sandbox.RenderAttributes",
		Fallback: "Halo 3 objects keep their empty attribute sets, which keeps them off the resident list" );
	public static readonly EngineHook RenderAttributesIsEmpty = new( Engine, "Sandbox.RenderAttributes", HookKind.Property, "IsEmpty", Returns: "System.Boolean", Fallback: SceneObjectAttributes.Fallback );
	public static readonly EngineHook SceneObjectNotifyChanged = new( Engine, "Sandbox.SceneObject", HookKind.Method, "NotifyChanged", Parameters: ["Sandbox.Rendering.SceneObjectChange"], Fallback: SceneObjectAttributes.Fallback );
	public static readonly EngineHook AttributesChange = new( Engine, "Sandbox.Rendering.SceneObjectChange", HookKind.EnumValue, "Attributes", Fallback: SceneObjectAttributes.Fallback );

	public static readonly EngineHook SkyboxScene = new( Engine, "Sandbox.Skybox3D", HookKind.Field, "skyboxScene", Returns: "Sandbox.Scene",
		Fallback: "Halo 3 3D skies tone map themselves twice and miss the level's lighting tables" );

	public static readonly EngineHook[] All =
	[
		AllScenes,
		SoundFromOgg, SoundPcmData, SoundChannels, SoundBitsPerSample,
		OpusOpen, OpusDecode, OpusClose, OpusPointer,
		FileSystemInner, MountProjectFileSystem, FileSystemMount,
		MapInstanceLoadedMap, SceneMapVisibility, VisibilityClusterCount,
		ModelBuilderAddMesh, ModelBuilderGroupChoice,
		CallbackBatchCurrent,
		SetSceneObjectFlag, NoOcclusionCulling,
		CameraPostProcess, LastLayerReadsMotion,
		SceneObjectAttributes, RenderAttributesIsEmpty, SceneObjectNotifyChanged, AttributesChange,
		SkyboxScene,
	];
}

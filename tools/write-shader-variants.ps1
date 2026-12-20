<#
.SYNOPSIS
Writes the mount's shader variants: copies of a shader with a define of their own.

.DESCRIPTION
The build cooks every deployed .shader into a .shader_c with s&box's ShaderCompiler. Some shaders also ship as a variant with a define of their own added near the top (see $variants), for variants that can't be a static combo: halo1_model_camo.shader is halo1_model.shader with HALO1_MODEL_CAMOUFLAGED, which makes it translucent, and s&box decides that per shader. halo1_model_skin.shader (HALO1_MODEL_SKIN) draws MCC's weapon skins: a variant rather than a combo, so the skins' extra textures and shading don't cost the other models anything. halo2_opaque_camo.shader (HALO2_OPAQUE_CAMO) is Halo 2's camouflaged model variant, translucent like halo1_model_camo.shader. halo3_shader_transparent.shader (HALO3_TRANSPARENT) is Halo 3's render method shader for its blended modes (translucent, blend mode as a combo), halo3_terrain.shader (HALO3_TERRAIN) its terrain (four materials by a blend map), halo3_water.shader (HALO3_WATER) its water (transparent, reading a copy of the frame for its refraction, which only the water should pay for).

Writes only the variants to -OutDir; the build copies the shaders themselves with the other assets. A variant whose text hasn't changed keeps its file and time. Shader files in -OutDir that are neither a source nor a variant (removed or renamed since an earlier build) are deleted, so the folder mirrors the sources.

.EXAMPLE
tools\write-shader-variants.ps1 -OutDir out\shaders
#>
param(
	# Where to write the variants.
	[Parameter( Mandatory )] [string] $OutDir,

	# The shaders the variants are made from. Defaults to the mount's.
	[string] $Source
)

$ErrorActionPreference = "Stop"
if ( -not $Source ) { $Source = Join-Path (Split-Path $PSScriptRoot -Parent) "src\Sandbox.Mounting.Blam\Assets\shaders" }
$Source = (Resolve-Path $Source).Path

$variants = @(
	@{ Name = "halo1_model_camo.shader"; From = "halo1_model.shader"; Define = "HALO1_MODEL_CAMOUFLAGED" },
	@{ Name = "halo1_model_skin.shader"; From = "halo1_model.shader"; Define = "HALO1_MODEL_SKIN" },
	@{ Name = "halo2_opaque_camo.shader"; From = "halo2_opaque.shader"; Define = "HALO2_OPAQUE_CAMO" },
	@{ Name = "halo3_shader_transparent.shader"; From = "halo3_shader.shader"; Define = "HALO3_TRANSPARENT" },
	@{ Name = "halo3_terrain.shader"; From = "halo3_shader.shader"; Define = "HALO3_TERRAIN" },
	@{ Name = "halo3_water.shader"; From = "halo3_shader.shader"; Define = "HALO3_WATER" },
	@{ Name = "halo3_fur.shader"; From = "halo3_shader.shader"; Define = "HALO3_FUR" }
)

New-Item -ItemType Directory -Force $OutDir | Out-Null
# The define goes at the top of a VFX shader's COMMON block, or right after a pass module's sbox/pass.slangh include.
$anchors = @( "(?m)^COMMON\s*\r?\n\{\r?\n", "(?m)^[ \t]*#include ""sbox/pass\.slangh""[^\r\n]*\r?\n" )
foreach ( $variant in $variants ) {
	$text = [IO.File]::ReadAllText( (Join-Path $Source $variant.From) )
	$anchor = $anchors | Where-Object { $text -match $_ } | Select-Object -First 1
	if ( $anchor ) { $text = [regex]::new( $anchor ).Replace( $text, { param( $m ) "$($m.Value)`t#define $($variant.Define) 1`r`n" }, 1 ) }
	if ( $text -notmatch [regex]::Escape( "#define $($variant.Define) 1" ) ) { throw "Couldn't add $($variant.Define) to $($variant.From)." }
	$target = Join-Path $OutDir $variant.Name
	if ( -not (Test-Path $target) -or [IO.File]::ReadAllText( $target ) -ne $text ) { [IO.File]::WriteAllText( $target, $text ) }
}

# Drop shader files left from sources that were removed or renamed.
$OutDir = (Resolve-Path $OutDir).Path
$ours = @{}
Get-ChildItem $Source -Recurse -File -Exclude *.meta | ForEach-Object { $ours[$_.FullName.Substring( $Source.Length ).TrimStart( '\' )] = $true }
$variants | ForEach-Object { $ours[$_.Name] = $true }
Get-ChildItem $OutDir -Recurse -File -Include *.shader, *.shader_c, *.hlsl, *.slangh, *.meta | Where-Object { -not $ours.ContainsKey( $_.FullName.Substring( $OutDir.Length ).TrimStart( '\' ) ) } | ForEach-Object {
	Remove-Item -LiteralPath $_.FullName
	Write-Host "Removed stale $($_.FullName)"
}
Write-Host "Wrote $($variants.Count) shader variants to $OutDir."

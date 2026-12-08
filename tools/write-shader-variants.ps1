<#
.SYNOPSIS
Writes the mount's shader variants: copies of a shader with a define of their own.

.DESCRIPTION
s&box compiles the shipped .shader sources itself on first use, so the build ships sources only. Some shaders also ship as a variant with a define added at the top of their COMMON section (see $variants), for variants that can't be a static combo: halo1_model_camo.shader is halo1_model.shader with HALO1_MODEL_CAMOUFLAGED, which makes it translucent, and s&box decides that per shader. halo1_model_skin.shader (HALO1_MODEL_SKIN) draws MCC's weapon skins: a variant rather than a combo, so the skins' extra textures and shading don't cost the other models anything. halo2_opaque_camo.shader (HALO2_OPAQUE_CAMO) is Halo 2's camouflaged model variant, translucent like halo1_model_camo.shader. halo3_shader_transparent.shader (HALO3_TRANSPARENT) is Halo 3's render method shader for its blended modes (translucent, blend mode as a combo), halo3_terrain.shader (HALO3_TERRAIN) its terrain (four materials by a blend map), halo3_water.shader (HALO3_WATER) its water (transparent, reading a copy of the frame for its refraction, which only the water should pay for).

Writes only the variants to -OutDir; the build copies the shaders themselves with the other assets. A variant whose text hasn't changed keeps its file and time.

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
	@{ Name = "halo3_water.shader"; From = "halo3_shader.shader"; Define = "HALO3_WATER" }
)

New-Item -ItemType Directory -Force $OutDir | Out-Null
foreach ( $variant in $variants ) {
	$text = [IO.File]::ReadAllText( (Join-Path $Source $variant.From) )
	$text = [regex]::Replace( $text, "(?m)^COMMON\s*\r?\n\{\r?\n", { param( $m ) "$($m.Value)`t#define $($variant.Define) 1`r`n" } )
	if ( $text -notmatch [regex]::Escape( "#define $($variant.Define) 1" ) ) { throw "Couldn't add $($variant.Define) to $($variant.From)." }
	$target = Join-Path $OutDir $variant.Name
	if ( -not (Test-Path $target) -or [IO.File]::ReadAllText( $target ) -ne $text ) { [IO.File]::WriteAllText( $target, $text ) }
}
Write-Host "Wrote $($variants.Count) shader variants to $OutDir."

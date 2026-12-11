"""Create the PAL5 material assets used by the managed frontend."""

import math
import sys

import unreal

DIRECTORY = "/Game/PAL5/Materials"
WHITE_TEXTURE = "/Engine/EngineResources/WhiteSquareTexture.WhiteSquareTexture"


def get_or_create(name):
    path = f"{DIRECTORY}/{name}"
    material = unreal.load_asset(path) if unreal.EditorAssetLibrary.does_asset_exist(path) else None
    if material is None:
        material = unreal.AssetToolsHelpers.get_asset_tools().create_asset(
            name, DIRECTORY, unreal.Material, unreal.MaterialFactoryNew())
    else:
        unreal.MaterialEditingLibrary.delete_all_material_expressions(material)
    if material is None:
        raise RuntimeError(f"Cannot create material {path}")
    return material


def node(material, kind, x, y, **properties):
    expression = unreal.MaterialEditingLibrary.create_material_expression(material, kind, x, y)
    for key, value in properties.items():
        expression.set_editor_property(key, value)
    return expression


def surface(name, masked=False, translucent=False, sky=False):
    material = get_or_create(name)
    mel = unreal.MaterialEditingLibrary
    # Opening-scene pass: PAL5 textures are authored in display space and the
    # original D3D9 pipeline's dynamic lighting is not reproduced yet. Render
    # unlit so terrain/objects/characters are visible at authored brightness;
    # a lit variant can be added once the lighting model is verified.
    material.set_editor_property("shading_model", unreal.MaterialShadingModel.MSM_UNLIT)
    if translucent:
        material.set_editor_property("blend_mode", unreal.BlendMode.BLEND_TRANSLUCENT)
    elif masked:
        material.set_editor_property("blend_mode", unreal.BlendMode.BLEND_MASKED)
        material.set_editor_property("opacity_mask_clip_value", 0.5)
    else:
        material.set_editor_property("blend_mode", unreal.BlendMode.BLEND_OPAQUE)
    material.set_editor_property("two_sided", masked or translucent or sky)

    white = unreal.load_asset(WHITE_TEXTURE)
    if white is None:
        raise RuntimeError("Cannot load the engine white texture.")
    diffuse = node(material, unreal.MaterialExpressionTextureSampleParameter2D, -600, -100,
                   parameter_name="Diffuse", texture=white)

    if sky:
        mel.connect_material_property(diffuse, "RGB", unreal.MaterialProperty.MP_EMISSIVE_COLOR)
    elif translucent:
        mel.connect_material_property(diffuse, "RGB", unreal.MaterialProperty.MP_EMISSIVE_COLOR)
        mel.connect_material_property(diffuse, "A", unreal.MaterialProperty.MP_OPACITY)
    else:
        mel.connect_material_property(diffuse, "RGB", unreal.MaterialProperty.MP_EMISSIVE_COLOR)
        if masked:
            mel.connect_material_property(diffuse, "A", unreal.MaterialProperty.MP_OPACITY_MASK)

    if not unreal.EditorAssetLibrary.save_loaded_asset(material):
        raise RuntimeError(f"Cannot save material {DIRECTORY}/{name}")


def surface_lit(name, masked=False):
    material = get_or_create(name)
    mel = unreal.MaterialEditingLibrary
    material.set_editor_property("shading_model", unreal.MaterialShadingModel.MSM_DEFAULT_LIT)
    material.set_editor_property("blend_mode",
                                 unreal.BlendMode.BLEND_MASKED if masked else unreal.BlendMode.BLEND_OPAQUE)
    if masked:
        material.set_editor_property("opacity_mask_clip_value", 0.5)
    material.set_editor_property("two_sided", masked)

    white = unreal.load_asset(WHITE_TEXTURE)
    if white is None:
        raise RuntimeError("Cannot load the engine white texture.")
    diffuse = node(material, unreal.MaterialExpressionTextureSampleParameter2D, -600, -100,
                   parameter_name="Diffuse", texture=white)
    mel.connect_material_property(diffuse, "RGB", unreal.MaterialProperty.MP_BASE_COLOR)
    if masked:
        mel.connect_material_property(diffuse, "A", unreal.MaterialProperty.MP_OPACITY_MASK)

    # PAL5 ships no ambient probe; a constant ambient term keeps shadowed
    # characters/terrain from going pure black under the single sun light.
    ambient = node(material, unreal.MaterialExpressionScalarParameter, -600, 60,
                   parameter_name="Ambient", default_value=0.45)
    tint = node(material, unreal.MaterialExpressionMultiply, -320, 40)
    mel.connect_material_expressions(diffuse, "RGB", tint, "A")
    mel.connect_material_expressions(ambient, "", tint, "B")
    mel.connect_material_property(tint, "", unreal.MaterialProperty.MP_EMISSIVE_COLOR)

    roughness = node(material, unreal.MaterialExpressionConstant, -600, 160)
    roughness.set_editor_property("r", 0.9)
    mel.connect_material_property(roughness, "", unreal.MaterialProperty.MP_ROUGHNESS)
    specular = node(material, unreal.MaterialExpressionConstant, -600, 240)
    specular.set_editor_property("r", 0.1)
    mel.connect_material_property(specular, "", unreal.MaterialProperty.MP_SPECULAR)

    if not unreal.EditorAssetLibrary.save_loaded_asset(material):
        raise RuntimeError(f"Cannot save material {DIRECTORY}/{name}")


def surface_normal(name):
    material = get_or_create(name)
    mel = unreal.MaterialEditingLibrary
    material.set_editor_property("shading_model", unreal.MaterialShadingModel.MSM_DEFAULT_LIT)
    material.set_editor_property("blend_mode", unreal.BlendMode.BLEND_OPAQUE)
    material.set_editor_property("two_sided", False)

    white = unreal.load_asset(WHITE_TEXTURE)
    if white is None:
        raise RuntimeError("Cannot load the engine white texture.")
    diffuse = node(material, unreal.MaterialExpressionTextureSampleParameter2D, -700, -100,
                   parameter_name="Diffuse", texture=white)
    normal_default = unreal.load_asset("/Engine/EngineMaterials/DefaultNormal.DefaultNormal")
    normal = node(material, unreal.MaterialExpressionTextureSampleParameter2D, -700, -420,
                  parameter_name="NormalMap", texture=normal_default or white)
    normal.set_editor_property("sampler_type", unreal.MaterialSamplerType.SAMPLERTYPE_NORMAL)
    mel.connect_material_property(diffuse, "RGB", unreal.MaterialProperty.MP_BASE_COLOR)
    mel.connect_material_property(normal, "RGB", unreal.MaterialProperty.MP_NORMAL)

    ambient = node(material, unreal.MaterialExpressionScalarParameter, -700, 100,
                   parameter_name="Ambient", default_value=0.45)
    tint = node(material, unreal.MaterialExpressionMultiply, -360, 40)
    mel.connect_material_expressions(diffuse, "RGB", tint, "A")
    mel.connect_material_expressions(ambient, "", tint, "B")
    mel.connect_material_property(tint, "", unreal.MaterialProperty.MP_EMISSIVE_COLOR)

    roughness = node(material, unreal.MaterialExpressionConstant, -700, 200)
    roughness.set_editor_property("r", 0.9)
    mel.connect_material_property(roughness, "", unreal.MaterialProperty.MP_ROUGHNESS)
    specular = node(material, unreal.MaterialExpressionConstant, -700, 280)
    specular.set_editor_property("r", 0.1)
    mel.connect_material_property(specular, "", unreal.MaterialProperty.MP_SPECULAR)

    if not unreal.EditorAssetLibrary.save_loaded_asset(material):
        raise RuntimeError(f"Cannot save material {DIRECTORY}/{name}")


def terrain_splat(name):
    """Runtime 4-layer terrain splat: color = sum(Layer_i * WeightMap.channel_i)."""
    material = get_or_create(name)
    mel = unreal.MaterialEditingLibrary
    material.set_editor_property("shading_model", unreal.MaterialShadingModel.MSM_DEFAULT_LIT)
    material.set_editor_property("blend_mode", unreal.BlendMode.BLEND_OPAQUE)
    material.set_editor_property("two_sided", False)

    white = unreal.load_asset(WHITE_TEXTURE)
    layers = []
    for i in range(4):
        layers.append(node(material, unreal.MaterialExpressionTextureSampleParameter2D,
                           -900, -320 + i * 220, parameter_name=f"Layer{i}", texture=white))
    weights = node(material, unreal.MaterialExpressionTextureSampleParameter2D,
                   -900, 640, parameter_name="WeightMap", texture=white)
    weights.set_editor_property("sampler_source", unreal.SamplerSourceMode.SSM_CLAMP_WORLD_GROUP_SETTINGS)
    weight_uv = node(material, unreal.MaterialExpressionTextureCoordinate,
                     -1150, 760, coordinate_index=1)
    mel.connect_material_expressions(weight_uv, "", weights, "UVs")

    channels = ["R", "G", "B", "A"]
    products = []
    for i in range(4):
        product = node(material, unreal.MaterialExpressionMultiply, -560, -320 + i * 220)
        mel.connect_material_expressions(layers[i], "RGB", product, "A")
        mel.connect_material_expressions(weights, channels[i], product, "B")
        products.append(product)

    sum01 = node(material, unreal.MaterialExpressionAdd, -300, -220)
    mel.connect_material_expressions(products[0], "", sum01, "A")
    mel.connect_material_expressions(products[1], "", sum01, "B")
    sum23 = node(material, unreal.MaterialExpressionAdd, -300, 120)
    mel.connect_material_expressions(products[2], "", sum23, "A")
    mel.connect_material_expressions(products[3], "", sum23, "B")
    total = node(material, unreal.MaterialExpressionAdd, -100, -60)
    mel.connect_material_expressions(sum01, "", total, "A")
    mel.connect_material_expressions(sum23, "", total, "B")

    # Terrain prelit vertex colour (.mp per-vertex D3DCOLOR); white when a
    # section carries no colours, so this is a no-op for unlit uploads.
    vertex_color = node(material, unreal.MaterialExpressionVertexColor, -240, 420)
    lit_total = node(material, unreal.MaterialExpressionMultiply, 60, 0)
    mel.connect_material_expressions(total, "", lit_total, "A")
    mel.connect_material_expressions(vertex_color, "RGB", lit_total, "B")
    mel.connect_material_property(lit_total, "", unreal.MaterialProperty.MP_BASE_COLOR)

    ambient = node(material, unreal.MaterialExpressionScalarParameter, -100, 200,
                   parameter_name="Ambient", default_value=0.45)
    emissive = node(material, unreal.MaterialExpressionMultiply, 220, 60)
    mel.connect_material_expressions(lit_total, "", emissive, "A")
    mel.connect_material_expressions(ambient, "", emissive, "B")
    mel.connect_material_property(emissive, "", unreal.MaterialProperty.MP_EMISSIVE_COLOR)

    roughness = node(material, unreal.MaterialExpressionConstant, -100, 340)
    roughness.set_editor_property("r", 0.9)
    mel.connect_material_property(roughness, "", unreal.MaterialProperty.MP_ROUGHNESS)
    specular = node(material, unreal.MaterialExpressionConstant, -100, 420)
    specular.set_editor_property("r", 0.1)
    mel.connect_material_property(specular, "", unreal.MaterialProperty.MP_SPECULAR)

    if not unreal.EditorAssetLibrary.save_loaded_asset(material):
        raise RuntimeError(f"Cannot save material {DIRECTORY}/{name}")


def grass_material(name):
    """Retail grass.psh model: grass * max(lightMap.r, 0.2) * ambColor, masked."""
    material = get_or_create(name)
    mel = unreal.MaterialEditingLibrary
    material.set_editor_property("shading_model", unreal.MaterialShadingModel.MSM_UNLIT)
    material.set_editor_property("blend_mode", unreal.BlendMode.BLEND_MASKED)
    material.set_editor_property("opacity_mask_clip_value", 0.5)
    material.set_editor_property("two_sided", True)

    white = unreal.load_asset(WHITE_TEXTURE)
    diffuse = node(material, unreal.MaterialExpressionTextureSampleParameter2D, -900, -120,
                   parameter_name="Diffuse", texture=white)
    lightmap = node(material, unreal.MaterialExpressionTextureSampleParameter2D, -900, 120,
                    parameter_name="LightMap", texture=white)
    lightmap_uv = node(material, unreal.MaterialExpressionTextureCoordinate, -1150, 220,
                       coordinate_index=1)
    mel.connect_material_expressions(lightmap_uv, "", lightmap, "UVs")

    floor_value = node(material, unreal.MaterialExpressionConstant, -620, 260)
    floor_value.set_editor_property("r", 0.2)
    lum = node(material, unreal.MaterialExpressionMax, -440, 160)
    mel.connect_material_expressions(lightmap, "R", lum, "A")
    mel.connect_material_expressions(floor_value, "", lum, "B")

    ambient = node(material, unreal.MaterialExpressionVectorParameter, -620, 360,
                   parameter_name="AmbientColor",
                   default_value=unreal.LinearColor(0.8, 0.78, 0.75, 1.0))
    tinted = node(material, unreal.MaterialExpressionMultiply, -240, 0)
    mel.connect_material_expressions(diffuse, "RGB", tinted, "A")
    mel.connect_material_expressions(lum, "", tinted, "B")
    colored = node(material, unreal.MaterialExpressionMultiply, -40, 80)
    mel.connect_material_expressions(tinted, "", colored, "A")
    mel.connect_material_expressions(ambient, "", colored, "B")
    mel.connect_material_property(colored, "", unreal.MaterialProperty.MP_EMISSIVE_COLOR)
    mel.connect_material_property(diffuse, "A", unreal.MaterialProperty.MP_OPACITY_MASK)

    # Retail grass.vsh: sway = sin(angle) * uv0.z * c4.y, where c4.x advances
    # 0.00458 rad per 50 Hz logic tick (0.229 rad/s) with no per-tuft phase,
    # c4.y = 2.0 world units, and the offset is added to both x and z.
    time = node(material, unreal.MaterialExpressionTime, -900, 900)
    speed = node(material, unreal.MaterialExpressionConstant, -1100, 980)
    speed.set_editor_property("r", 0.229)
    tick = node(material, unreal.MaterialExpressionMultiply, -700, 900)
    mel.connect_material_expressions(time, "", tick, "A")
    mel.connect_material_expressions(speed, "", tick, "B")
    wave = node(material, unreal.MaterialExpressionSine, -360, 960)
    wave.set_editor_property("period", math.tau)
    mel.connect_material_expressions(tick, "", wave, "")
    vertex_color = node(material, unreal.MaterialExpressionVertexColor, -900, 1040)
    weighted = node(material, unreal.MaterialExpressionMultiply, -200, 900)
    mel.connect_material_expressions(wave, "", weighted, "A")
    mel.connect_material_expressions(vertex_color, "R", weighted, "B")
    amplitude = node(material, unreal.MaterialExpressionConstant, -200, 1040)
    amplitude.set_editor_property("r", 2.0)
    sway = node(material, unreal.MaterialExpressionMultiply, -20, 900)
    mel.connect_material_expressions(weighted, "", sway, "A")
    mel.connect_material_expressions(amplitude, "", sway, "B")
    append2 = node(material, unreal.MaterialExpressionAppendVector, 260, 900)
    mel.connect_material_expressions(sway, "", append2, "A")
    negative = node(material, unreal.MaterialExpressionMultiply, 150, 1000, const_b=-1.0)
    mel.connect_material_expressions(sway, "", negative, "A")
    mel.connect_material_expressions(negative, "", append2, "B")
    zero = node(material, unreal.MaterialExpressionConstant, 260, 1040)
    zero.set_editor_property("r", 0.0)
    append3 = node(material, unreal.MaterialExpressionAppendVector, 400, 900)
    mel.connect_material_expressions(append2, "", append3, "A")
    mel.connect_material_expressions(zero, "", append3, "B")
    mel.connect_material_property(append3, "", unreal.MaterialProperty.MP_WORLD_POSITION_OFFSET)

    if not unreal.EditorAssetLibrary.save_loaded_asset(material):
        raise RuntimeError(f"Cannot save material {DIRECTORY}/{name}")


def water_material(name):
    material = get_or_create(name)
    mel = unreal.MaterialEditingLibrary
    material.set_editor_property("shading_model", unreal.MaterialShadingModel.MSM_DEFAULT_LIT)
    material.set_editor_property("blend_mode", unreal.BlendMode.BLEND_TRANSLUCENT)
    material.set_editor_property("two_sided", True)
    material.set_editor_property("tangent_space_normal", False)

    waves = node(material, unreal.MaterialExpressionTextureObjectParameter, -900, -420,
                 parameter_name="Waves", texture=unreal.load_asset(WHITE_TEXTURE))
    uv = node(material, unreal.MaterialExpressionTextureCoordinate, -900, -280)
    time = node(material, unreal.MaterialExpressionTime, -900, -160)
    scroll = node(material, unreal.MaterialExpressionScalarParameter, -900, -40,
                  parameter_name="WaveScroll", default_value=0.02)
    weight = node(material, unreal.MaterialExpressionScalarParameter, -900, 80,
                  parameter_name="WaveWeight", default_value=0.0)
    normal = node(material, unreal.MaterialExpressionCustom, -610, -260,
                  description="PAL5 water wave normals",
                  output_type=unreal.CustomMaterialOutputType.CMOT_FLOAT3)
    inputs = []
    for input_name in ("Waves", "UV", "Seconds", "Scroll", "Weight"):
        custom_input = unreal.CustomInput()
        custom_input.set_editor_property("input_name", input_name)
        inputs.append(custom_input)
    normal.set_editor_property("inputs", inputs)
    normal.set_editor_property("code", """
float phase = frac(Seconds * 0.01) * Scroll;
float3 n = Texture2DSample(Waves, WavesSampler, UV + float2(phase * 200, 0)).rgb;
n += Texture2DSample(Waves, WavesSampler, UV * 2 + float2(phase * 400, 0)).rgb;
n += Texture2DSample(Waves, WavesSampler, UV * 4 + float2(phase * 200, 0)).rgb;
n += Texture2DSample(Waves, WavesSampler, UV * 8 + float2(phase * 100, 0)).rgb;
n = n * 0.5 - 1.0;
return normalize(float3(n.y * Weight, -n.x * Weight, max(n.z, 0.01)));
""")
    for source, target in [(waves, "Waves"), (uv, "UV"), (time, "Seconds"),
                           (scroll, "Scroll"), (weight, "Weight")]:
        mel.connect_material_expressions(source, "", normal, target)
    mel.connect_material_property(normal, "", unreal.MaterialProperty.MP_NORMAL)

    tint = node(material, unreal.MaterialExpressionVectorParameter, -900, 260,
                parameter_name="WaterTint",
                default_value=unreal.LinearColor(1.0, 1.0, 1.0, 1.0))
    color = node(material, unreal.MaterialExpressionMultiply, -610, 260, const_b=0.10)
    mel.connect_material_expressions(tint, "RGB", color, "A")
    mel.connect_material_property(color, "", unreal.MaterialProperty.MP_BASE_COLOR)

    # Keep the background visible head-on. UE translucency approximates the
    # retail composite until its separate reflection/refraction passes exist.
    fresnel = node(material, unreal.MaterialExpressionFresnel, -610, 420)
    mel.connect_material_expressions(normal, "", fresnel, "Normal")
    opacity = node(material, unreal.MaterialExpressionLinearInterpolate, -340, 420,
                   const_a=0.14, const_b=0.64)
    mel.connect_material_expressions(fresnel, "", opacity, "Alpha")
    mel.connect_material_property(opacity, "", unreal.MaterialProperty.MP_OPACITY)

    roughness = node(material, unreal.MaterialExpressionConstant, -620, 600, r=0.10)
    mel.connect_material_property(roughness, "", unreal.MaterialProperty.MP_ROUGHNESS)
    if not unreal.EditorAssetLibrary.save_loaded_asset(material):
        raise RuntimeError(f"Cannot save material {DIRECTORY}/{name}")


GENERATORS = {
    "M_Pal5Surface": (surface, {}),
    "M_Pal5Masked": (surface, {"masked": True}),
    "M_Pal5Trans": (surface, {"translucent": True}),
    "M_Pal5Sky": (surface, {"sky": True}),
    "M_Pal5SurfaceLit": (surface_lit, {}),
    "M_Pal5MaskedLit": (surface_lit, {"masked": True}),
    "M_Pal5SurfaceLitNormal": (surface_normal, {}),
    "M_Pal5Water": (water_material, {}),
    "M_Pal5TerrainSplat": (terrain_splat, {}),
    "M_Pal5Grass": (grass_material, {}),
}

for asset_name in sys.argv[1:] or GENERATORS:
    generate, options = GENERATORS[asset_name]
    generate(asset_name, **options)
    unreal.log(f"Saved PAL5 material {asset_name}")

"""Create the PAL5 material assets used by the managed frontend."""

import math
import os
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
    if not sky:
        material.set_editor_property("used_with_instanced_static_meshes", True)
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
        # Compensate for blue highlights compressed by the display curve.
        sky_color = custom_expression(material, -260, -100, "Sky display conversion",
                                      {"SkyRGB": (diffuse, "RGB")},
                                      "return SkyRGB * float3(0.84, 1.04, 1.32);")
        mel.connect_material_property(sky_color, "", unreal.MaterialProperty.MP_EMISSIVE_COLOR)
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
    material.set_editor_property("used_with_instanced_static_meshes", True)
    material.set_editor_property("used_with_skeletal_mesh", True)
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
    scene_lighting(material, diffuse, "RGB", prop=True)
    if masked:
        mel.connect_material_property(diffuse, "A", unreal.MaterialProperty.MP_OPACITY_MASK)

    roughness = node(material, unreal.MaterialExpressionConstant, -600, 160)
    roughness.set_editor_property("r", 0.9)
    mel.connect_material_property(roughness, "", unreal.MaterialProperty.MP_ROUGHNESS)
    specular = node(material, unreal.MaterialExpressionConstant, -600, 240)
    specular.set_editor_property("r", 0.1)
    mel.connect_material_property(specular, "", unreal.MaterialProperty.MP_SPECULAR)

    if not unreal.EditorAssetLibrary.save_loaded_asset(material):
        raise RuntimeError(f"Cannot save material {DIRECTORY}/{name}")


def surface_normal(name, masked=False):
    material = get_or_create(name)
    material.set_editor_property("used_with_instanced_static_meshes", True)
    material.set_editor_property("used_with_skeletal_mesh", True)
    mel = unreal.MaterialEditingLibrary
    material.set_editor_property("shading_model", unreal.MaterialShadingModel.MSM_DEFAULT_LIT)
    material.set_editor_property("blend_mode", unreal.BlendMode.BLEND_MASKED if masked
                                 else unreal.BlendMode.BLEND_OPAQUE)
    material.set_editor_property("two_sided", masked)
    if masked:
        material.set_editor_property("opacity_mask_clip_value", 0.5)

    white = unreal.load_asset(WHITE_TEXTURE)
    if white is None:
        raise RuntimeError("Cannot load the engine white texture.")
    diffuse = node(material, unreal.MaterialExpressionTextureSampleParameter2D, -700, -100,
                   parameter_name="Diffuse", texture=white)
    normal_default = unreal.load_asset("/Engine/EngineMaterials/DefaultNormal.DefaultNormal")
    normal = node(material, unreal.MaterialExpressionTextureSampleParameter2D, -700, -420,
                  parameter_name="NormalMap", texture=normal_default or white)
    normal.set_editor_property("sampler_type", unreal.MaterialSamplerType.SAMPLERTYPE_NORMAL)
    scene_lighting(material, diffuse, "RGB", prop=True)
    if not mel.connect_material_property(normal, "RGB", unreal.MaterialProperty.MP_NORMAL):
        raise RuntimeError(f"Cannot connect {name} normal")
    if masked and not mel.connect_material_property(diffuse, "A", unreal.MaterialProperty.MP_OPACITY_MASK):
        raise RuntimeError(f"Cannot connect {name} alpha")

    roughness = node(material, unreal.MaterialExpressionConstant, -700, 200)
    roughness.set_editor_property("r", 0.9)
    mel.connect_material_property(roughness, "", unreal.MaterialProperty.MP_ROUGHNESS)
    specular = node(material, unreal.MaterialExpressionConstant, -700, 280)
    specular.set_editor_property("r", 0.1)
    mel.connect_material_property(specular, "", unreal.MaterialProperty.MP_SPECULAR)

    if not unreal.EditorAssetLibrary.save_loaded_asset(material):
        raise RuntimeError(f"Cannot save material {DIRECTORY}/{name}")


def custom_expression(material, x, y, description, sources, code):
    expression = node(material, unreal.MaterialExpressionCustom, x, y,
                      description=description, output_type=unreal.CustomMaterialOutputType.CMOT_FLOAT3)
    inputs = []
    for pin in sources:
        value = unreal.CustomInput()
        value.set_editor_property("input_name", pin)
        inputs.append(value)
    expression.set_editor_property("inputs", inputs)
    expression.set_editor_property("code", code)
    for pin, (source, output) in sources.items():
        if not unreal.MaterialEditingLibrary.connect_material_expressions(source, output, expression, pin):
            raise RuntimeError(f"Cannot connect {description} input {pin}")
    return expression


def scene_lighting(material, albedo, output, prop=False):
    mel = unreal.MaterialEditingLibrary
    ambient = node(material, unreal.MaterialExpressionVectorParameter, 70, 550,
                   parameter_name="SceneAmbient", default_value=unreal.LinearColor(1, 1, 1, 1))
    lighting = node(material, unreal.MaterialExpressionTextureCoordinate, 50, -240, coordinate_index=2)
    fill = node(material, unreal.MaterialExpressionVectorParameter, 50, -440,
                parameter_name="SceneFill", default_value=unreal.LinearColor(0, 0, 0, 1))
    depth = node(material, unreal.MaterialExpressionPixelDepth, 330, 810)
    span = node(material, unreal.MaterialExpressionVectorParameter, 330, 980,
                parameter_name="FogSpan", default_value=unreal.LinearColor(0, 0, 0, 0))
    tint = node(material, unreal.MaterialExpressionVectorParameter, 330, 1180,
                parameter_name="PropFog", default_value=unreal.LinearColor(0, 0, 0, 0))
    if not prop:
        # Retail terra.vsh passes the baked colour independently of N.L.
        # UE applies shadow visibility later. Supply the fogged shadow endpoint
        # as emissive and let the directional light add the difference.
        sun = node(material, unreal.MaterialExpressionVectorParameter, 50, -610,
                   parameter_name="TerrainSun", default_value=unreal.LinearColor(0.6, 0.6, 0.6, 1))
        baked = node(material, unreal.MaterialExpressionVertexColor, -240, 420)
        inputs = {
            "LayerColor": (albedo, output), "Bake": (baked, ""), "FloorRGB": (ambient, "RGB"),
            "Tint": (tint, "RGB"), "Depth": (depth, ""), "Span": (span, "RGB")
        }
        common = """
float fog = saturate((Depth - Span.x) * Span.y);
// UE samples sRGB DDS as linear. Recover display RGB for the retail light product.
float3 diffuse = min(12.92 * LayerColor, 1.055 * pow(max(LayerColor, 0.0031308), 1.0 / 2.4) - 0.055);
float3 ambient = sqrt(max(FloorRGB, 0));
"""
        # Convert both display-space endpoints back to linear before UE
        # interpolates them with its own shadow visibility.
        linear = """
return lerp(rgb / 12.92, pow((rgb + 0.055) / 1.055, 2.4), step(0.04045, rgb));
"""
        emissive = custom_expression(material, 850, 590, "Terrain shadow and fog", inputs, common + """
float3 rgb = lerp(diffuse * saturate(Bake.rgb * ambient), Tint, fog);
""" + linear)
        direct = custom_expression(material, 850, -200, "Terrain direct light", {
            **inputs, "Terms": (lighting, ""), "FillColor": (fill, "RGB"), "SunRGB": (sun, "RGB")
        }, common + """
float3 light = ambient + SunRGB * Terms.x + FillColor * saturate(5 * Terms.x);
float3 rgb = lerp(diffuse * saturate(Bake.rgb * light), Tint, fog);
""" + linear)
        direct = custom_expression(material, 1210, -120, "Terrain sun response", {
            "Lit": (direct, ""), "Shade": (emissive, ""), "Terms": (lighting, ""), "SunRGB": (sun, "RGB")
        }, """
// The directional light already supplies the ENV sun tint and projected cosine.
return max(Lit - Shade, 0) / max(SunRGB * Terms.y, 0.01);
""")
        mel.connect_material_property(direct, "", unreal.MaterialProperty.MP_BASE_COLOR)
        mel.connect_material_property(emissive, "", unreal.MaterialProperty.MP_EMISSIVE_COLOR)
        return

    direct = custom_expression(material, 340, -200, "Scene direct light", {
        "Albedo": (albedo, output), "Terms": (lighting, ""), "FillColor": (fill, "RGB")
    }, "return Albedo * (1.0 + Terms.x + Terms.y * FillColor);")
    gain = node(material, unreal.MaterialExpressionScalarParameter, 70, 770,
                parameter_name="Ambient", default_value=0.45)
    indirect = node(material, unreal.MaterialExpressionMultiply, 350, 420)
    mel.connect_material_expressions(albedo, output, indirect, "A")
    mel.connect_material_expressions(ambient, "RGB", indirect, "B")
    emissive = node(material, unreal.MaterialExpressionMultiply, 570, 530)
    mel.connect_material_expressions(indirect, "", emissive, "A")
    mel.connect_material_expressions(gain, "", emissive, "B")
    # The original blends fog in display space after shadow evaluation.
    # UE shades the sun later, so attenuate it separately from ambient.
    direct = custom_expression(material, 850, -200, "Prop sun transmission", {
        "Source": (direct, ""), "Depth": (depth, ""), "Span": (span, "RGB")
    }, "return Source * (1 - saturate((Depth - Span.x) * Span.y));")
    emissive = custom_expression(material, 850, 590, "Prop distance fog", {
        "Source": (emissive, ""), "Tint": (tint, "RGB"), "Depth": (depth, ""), "Span": (span, "RGB")
    }, """
float f = saturate((Depth - Span.x) * Span.y);
float3 display = lerp(sqrt(max(0, Source)), Tint, f);
return display * display;
""")
    mel.connect_material_property(direct, "", unreal.MaterialProperty.MP_BASE_COLOR)
    mel.connect_material_property(emissive, "", unreal.MaterialProperty.MP_EMISSIVE_COLOR)


def actor_material(name, edge=False):
    """PAL5 skinned parts. The fringe shares the base draw's geometry and UVs."""
    material = get_or_create(name)
    mel = unreal.MaterialEditingLibrary
    material.set_editor_property("used_with_skeletal_mesh", True)
    material.set_editor_property("two_sided", True)
    material.set_editor_property("blend_mode", unreal.BlendMode.BLEND_TRANSLUCENT if edge
                                 else unreal.BlendMode.BLEND_MASKED)
    material.set_editor_property("shading_model", unreal.MaterialShadingModel.MSM_UNLIT if edge
                                 else unreal.MaterialShadingModel.MSM_DEFAULT_LIT)
    if not edge:
        material.set_editor_property("opacity_mask_clip_value", 0.5)

    def param(key, y, default=(0, 0, 0, 0)):
        return node(material, unreal.MaterialExpressionVectorParameter, -960, y,
                    parameter_name=key, default_value=unreal.LinearColor(*default))

    def connect(src, prop):
        if not mel.connect_material_property(src, "", prop):
            raise RuntimeError(f"Cannot connect {name} {prop}")

    white = unreal.load_asset(WHITE_TEXTURE)
    tex = node(material, unreal.MaterialExpressionTextureSampleParameter2D, -960, -510,
               parameter_name="Diffuse", texture=white)
    bump = node(material, unreal.MaterialExpressionTextureSampleParameter2D, -960, -260,
                parameter_name="NormalMap", texture=white)
    floor = param("ActorFloor", 0, (1, 1, 1, 1))
    sun = param("SunRGB", 210)
    light = param("ToSun", 420)
    projected = param("ToShadowLight", 630)
    gloss = param("ActorGloss", 840)
    span = param("FogSpan", 1050)
    tint = param("PropFog", 1260)
    normal = node(material, unreal.MaterialExpressionPixelNormalWS, -520, -570)
    eye = node(material, unreal.MaterialExpressionCameraVectorWS, -520, -420)
    depth = node(material, unreal.MaterialExpressionPixelDepth, -520, -270)
    cutoff = node(material, unreal.MaterialExpressionScalarParameter, -520, -120,
                  parameter_name="AlphaCut", default_value=200.0 / 255.0)
    alpha = custom_expression(material, 500, -480, "Actor coverage", {
        "Coverage": (tex, "A"), "Cutoff": (cutoff, ""), "AlphaGloss": (gloss, "A")
    }, "return Coverage * (1 - step(Cutoff, Coverage));" if edge else
       "return max(AlphaGloss, step(Cutoff, Coverage));")
    alpha.set_editor_property("output_type", unreal.CustomMaterialOutputType.CMOT_FLOAT1)
    connect(alpha, unreal.MaterialProperty.MP_OPACITY if edge else unreal.MaterialProperty.MP_OPACITY_MASK)

    common = {
        "Albedo": (tex, "RGB"), "FloorRGB": (floor, "RGB"),
        "Depth": (depth, ""), "Span": (span, "RGB"), "Tint": (tint, "RGB")
    }
    # The two BC colour samples are sRGB views. Restore the D3D9 byte
    # domain, then apply fog before converting either endpoint to linear.
    start = """
float3 base = min(12.92 * Albedo, 1.055 * pow(max(Albedo, 0.0031308), 1.0 / 2.4) - 0.055);
float f = saturate((Depth - Span.x) * Span.y);
"""
    finish = """
rgb = lerp(saturate(rgb), Tint, f);
return lerp(rgb / 12.92, pow((rgb + 0.055) / 1.055, 2.4), step(0.04045, rgb));
"""
    lit = custom_expression(material, 30, -100, "Actor directional lighting", {
        **common, "Detail": (bump, "RGB"), "Coverage": (tex, "A"),
        "GeoN": (normal, ""), "EyeDir": (eye, ""), "L": (light, "RGB"),
        "Sun": (sun, "RGB"), "Gloss": (gloss, "RGB"), "AlphaGloss": (gloss, "A")
    }, start + """
float3 n = GeoN;
float shine = 0;
[branch] if (Gloss.z > 0)
{
    // skin_attach_n constructs its basis from the light ray, not UV tangents.
    // The PAL-to-UE axis conversion reverses handedness for both cross products.
    float3 t = cross(L, n);
    float3 raw = min(12.92 * Detail, 1.055 * pow(max(Detail, 0.0031308), 1.0 / 2.4) - 0.055) - 0.5;
    if (dot(t,t) > 1e-6 && dot(raw,raw) > 1e-6)
    {
        t = normalize(t);
        n = normalize(raw.x * t + raw.y * cross(t, n) + raw.z * n);
    }
    if (dot(GeoN,L) > 0 && dot(n,L) > 0)
        shine = Gloss.x * pow(max(1e-6, saturate(dot(reflect(-L,n), EyeDir))), Gloss.y)
              * lerp(1, Coverage, AlphaGloss);
}
float3 rgb = base * saturate(FloorRGB + Sun * saturate(dot(n,L))) + Sun * shine;
""" + finish)
    if edge:
        connect(lit, unreal.MaterialProperty.MP_EMISSIVE_COLOR)
    else:
        shade = custom_expression(material, 30, 730, "Actor shadow floor", common,
                                  start + "float3 rgb = base * FloorRGB;" + finish)
        # Use the UE directional shadow for visibility only. Compensate for
        # the projected light's different elevation and diffuse colour.
        direct = custom_expression(material, 530, 80, "Actor shadow response", {
            "Lit": (lit, ""), "Shade": (shade, ""), "Sun": (sun, "RGB"),
            "GeoN": (normal, ""), "Projected": (projected, "RGB")
        }, "return max(Lit - Shade, 0) / max(Sun * saturate(dot(GeoN, Projected)), 0.01);")
        connect(shade, unreal.MaterialProperty.MP_EMISSIVE_COLOR)
        connect(direct, unreal.MaterialProperty.MP_BASE_COLOR)
        connect(node(material, unreal.MaterialExpressionConstant, 500, 400, r=0.0),
                unreal.MaterialProperty.MP_SPECULAR)
        connect(node(material, unreal.MaterialExpressionConstant, 500, 570, r=1.0),
                unreal.MaterialProperty.MP_ROUGHNESS)
    if not unreal.EditorAssetLibrary.save_loaded_asset(material):
        raise RuntimeError(f"Cannot save material {DIRECTORY}/{name}")


def tree_material(name):
    material = get_or_create(name)
    mel = unreal.MaterialEditingLibrary
    material.set_editor_property("shading_model", unreal.MaterialShadingModel.MSM_UNLIT)
    material.set_editor_property("blend_mode", unreal.BlendMode.BLEND_MASKED)
    material.set_editor_property("two_sided", True)
    material.set_editor_property("opacity_mask_clip_value", 0.4)
    diffuse = node(material, unreal.MaterialExpressionTextureSampleParameter2D, -1050, -450,
                   parameter_name="Diffuse", texture=unreal.load_asset(WHITE_TEXTURE))
    tint = node(material, unreal.MaterialExpressionVertexColor, -1050, -180)
    corner = node(material, unreal.MaterialExpressionTextureCoordinate, -1050, 160, coordinate_index=1)
    sun = node(material, unreal.MaterialExpressionVectorParameter, -1050, -710, parameter_name="ToSun")
    # D3D9 tree.vsh has two diffuse terms, one from the crown and one from
    # the five card normals. Interpolate the result, not the normals.
    light = custom_expression(material, -740, -640, "Leaf vertex lighting", {
        "Corner": (corner, ""), "Crown": (tint, ""), "Sun": (sun, "RGB"),
    }, """
float2 side = sign(Corner);
float3 normal = normalize(-side.x * ResolvedView.ViewRight + side.y * ResolvedView.ViewUp
                          - 0.2 * ResolvedView.ViewForward);
return Crown.rgb * 2 + max(0, dot(normal, Sun));
""")
    interp = node(material, unreal.MaterialExpressionVertexInterpolator, -450, -630)
    if not mel.connect_material_expressions(light, "", interp, ""):
        raise RuntimeError("Cannot connect tree lighting interpolator")
    depth = node(material, unreal.MaterialExpressionPixelDepth, -450, -900)
    span = node(material, unreal.MaterialExpressionVectorParameter, -450, -1100,
                parameter_name="FogSpan", default_value=unreal.LinearColor(0, 0, 0, 0))
    fog = node(material, unreal.MaterialExpressionVectorParameter, -450, -1300,
               parameter_name="PropFog", default_value=unreal.LinearColor(0, 0, 0, 0))
    color = custom_expression(material, -180, -440, "Display-space canopy lighting", {
        "Leaf": (diffuse, "RGB"), "Light": (interp, ""), "Depth": (depth, ""),
        "Span": (span, "RGB"), "FogRGB": (fog, "RGB")
    }, """
float3 display = min(12.92 * Leaf, 1.055 * pow(max(Leaf, 0.0031308), 1.0 / 2.4) - 0.055);
float3 rgb = lerp(display * Light, FogRGB, saturate((Depth - Span.x) * Span.y));
return lerp(rgb / 12.92, pow((rgb + 0.055) / 1.055, 2.4), step(0.04045, rgb));
""")
    mel.connect_material_property(color, "", unreal.MaterialProperty.MP_EMISSIVE_COLOR)

    # The retail tree shadow rejects alpha below 0.8. Keep the main pass softer.
    mask = node(material, unreal.MaterialExpressionShadowReplace, -340, -180)
    shadow_alpha = node(material, unreal.MaterialExpressionMultiply, -640, -100, const_b=0.5)
    mel.connect_material_expressions(diffuse, "A", shadow_alpha, "A")
    mel.connect_material_expressions(diffuse, "A", mask, "Default")
    mel.connect_material_expressions(shadow_alpha, "", mask, "Shadow")
    mel.connect_material_property(mask, "", unreal.MaterialProperty.MP_OPACITY_MASK)

    # Static vertices are already light-facing. UV1 stores signed corner distances.
    right = node(material, unreal.MaterialExpressionVectorParameter, -1050, 300, parameter_name="ShadowRight")
    up = node(material, unreal.MaterialExpressionVectorParameter, -1050, 480, parameter_name="ShadowUp")
    # Recompute bend from each pass's own expanded corner. Retail c15
    # supplies two phases and two varying amplitudes. The oscillators below
    # approximate the captured envelopes without ticking individual trees.
    wind = node(material, unreal.MaterialExpressionTextureCoordinate, -1050, 750, coordinate_index=2)
    center = node(material, unreal.MaterialExpressionTextureCoordinate, -1050, 930, coordinate_index=3)
    time = node(material, unreal.MaterialExpressionTime, -1050, 1110)
    sources = {"Corner": (corner, ""), "WindParams": (wind, ""), "CenterXY": (center, ""),
               "Seconds": (time, ""), "Seed": (tint, "A"),
               "LightRight": (right, "RGB"), "LightUp": (up, "RGB")}
    motion = """
float3 base = Corner.x * LightRight + Corner.y * LightUp;
float3 expanded = Corner.x * axisX + Corner.y * axisY;
float2 delta = abs(CenterXY + float2(-expanded.y, expanded.z));
float bend = (delta.x * 0.5 + delta.y) * 0.01 * WindParams.x;
float phase = Seed * 6.2831853;
float gust = 0.5 + 0.5 * sin(Seconds * 0.48 + phase);
float primary = Seconds * 0.52 + phase;
float secondary = (Seconds * 0.83 + phase) * WindParams.y;
float2 drift = float2(cos(primary), sin(primary + 0.5)) * (1 + gust)
             + float2(cos(secondary), sin(secondary + 0.5)) * (0.44 - gust * 0.24);
return expanded - base + bend * (drift.x * axisX + drift.y * axisY);
"""
    main = custom_expression(material, -560, 140, "View-facing wind", sources,
                             "float3 axisX = -ResolvedView.ViewRight, axisY = ResolvedView.ViewUp;" + motion)
    shadow = custom_expression(material, -560, 700, "Shadow wind", sources,
                               "float3 axisX = LightRight, axisY = LightUp;" + motion)
    switch = node(material, unreal.MaterialExpressionShadowReplace, -220, 300)
    mel.connect_material_expressions(main, "", switch, "Default")
    mel.connect_material_expressions(shadow, "", switch, "Shadow")
    mel.connect_material_property(switch, "", unreal.MaterialProperty.MP_WORLD_POSITION_OFFSET)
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

    scene_lighting(material, total, "")

    roughness = node(material, unreal.MaterialExpressionConstant, -100, 340)
    roughness.set_editor_property("r", 0.9)
    mel.connect_material_property(roughness, "", unreal.MaterialProperty.MP_ROUGHNESS)
    specular = node(material, unreal.MaterialExpressionConstant, -100, 420)
    specular.set_editor_property("r", 0.1)
    mel.connect_material_property(specular, "", unreal.MaterialProperty.MP_SPECULAR)

    if not unreal.EditorAssetLibrary.save_loaded_asset(material):
        raise RuntimeError(f"Cannot save material {DIRECTORY}/{name}")


def grass_material(name, edge=False):
    """Use grass_sm shading, including shadow attenuation and distance fog."""
    material = get_or_create(name)
    mel = unreal.MaterialEditingLibrary
    material.set_editor_property("shading_model", unreal.MaterialShadingModel.MSM_DEFAULT_LIT)
    material.set_editor_property("tangent_space_normal", False)
    if edge:
        material.set_editor_property("blend_mode", unreal.BlendMode.BLEND_TRANSLUCENT)
        material.set_editor_property("translucency_lighting_mode",
                                     unreal.TranslucencyLightingMode.TLM_SURFACE_PER_PIXEL_LIGHTING)
    else:
        material.set_editor_property("blend_mode", unreal.BlendMode.BLEND_MASKED)
        material.set_editor_property("opacity_mask_clip_value", 2.0 / 3.0)
    material.set_editor_property("two_sided", True)

    white = unreal.load_asset(WHITE_TEXTURE)
    diffuse = node(material, unreal.MaterialExpressionTextureSampleParameter2D, -900, -120,
                   parameter_name="Diffuse", texture=white)
    diffuse.set_editor_property("sampler_source", unreal.SamplerSourceMode.SSM_CLAMP_WORLD_GROUP_SETTINGS)
    shade = node(material, unreal.MaterialExpressionScalarParameter, -900, 140,
                 parameter_name="Shade", default_value=0.65)
    sun_response = node(material, unreal.MaterialExpressionVectorParameter, -900, 260,
                        parameter_name="SunResponse", default_value=unreal.LinearColor(1, 1, 1, 1))
    depth = node(material, unreal.MaterialExpressionPixelDepth, -900, 380)
    span = node(material, unreal.MaterialExpressionVectorParameter, -900, 480,
                parameter_name="FogSpan", default_value=unreal.LinearColor(0, 0, 0, 0))
    tint = node(material, unreal.MaterialExpressionVectorParameter, -900, 630,
                parameter_name="PropFog", default_value=unreal.LinearColor(0, 0, 0, 0))
    ambient = custom_expression(material, -430, 250, "Grass shadow floor", {
        "Art": (diffuse, "RGB"), "Shade": (shade, ""), "Depth": (depth, ""),
        "Span": (span, "RGB"), "Tint": (tint, "RGB")
    }, """
float f = saturate((Depth - Span.x) * Span.y);
float3 display = min(12.92 * Art, 1.055 * pow(max(Art, 0.0031308), 1.0 / 2.4) - 0.055);
float3 rgb = lerp(display * Shade, Tint, f);
return lerp(rgb / 12.92, pow((rgb + 0.055) / 1.055, 2.4), step(0.04045, rgb));
""")
    sun = custom_expression(material, -410, 0, "Grass direct light", {
        "Art": (diffuse, "RGB"), "Shade": (shade, ""), "Response": (sun_response, "RGB"),
        "Depth": (depth, ""), "Span": (span, "RGB"), "Tint": (tint, "RGB")
    }, """
float f = saturate((Depth - Span.x) * Span.y);
float3 display = min(12.92 * Art, 1.055 * pow(max(Art, 0.0031308), 1.0 / 2.4) - 0.055);
float3 shadeDisplay = lerp(display * Shade, Tint, f);
float3 litDisplay = lerp(display, Tint, f);
float3 shadeLinear = lerp(shadeDisplay / 12.92, pow((shadeDisplay + 0.055) / 1.055, 2.4), step(0.04045, shadeDisplay));
float3 litLinear = lerp(litDisplay / 12.92, pow((litDisplay + 0.055) / 1.055, 2.4), step(0.04045, litDisplay));
return max(litLinear - shadeLinear, 0) / max(Response, 0.01);
""")
    mel.connect_material_property(ambient, "", unreal.MaterialProperty.MP_EMISSIVE_COLOR)
    mel.connect_material_property(sun, "", unreal.MaterialProperty.MP_BASE_COLOR)
    up = node(material, unreal.MaterialExpressionConstant3Vector, 360, 380,
              constant=unreal.LinearColor(0, 0, 1, 0))
    normal = node(material, unreal.MaterialExpressionMultiply, 600, 370)
    sign = node(material, unreal.MaterialExpressionTwoSidedSign, 360, 530)
    mel.connect_material_expressions(up, "", normal, "A")
    mel.connect_material_expressions(sign, "", normal, "B")
    mel.connect_material_property(normal, "", unreal.MaterialProperty.MP_NORMAL)
    specular = node(material, unreal.MaterialExpressionConstant, 580, 610, r=0.0)
    mel.connect_material_property(specular, "", unreal.MaterialProperty.MP_SPECULAR)
    # D3D9 writes depth while blending. Keep solid texels in the depth
    # pass and draw only the surviving partial coverage in a second pass.
    if edge:
        opacity = node(material, unreal.MaterialExpressionCustom, -360, -400,
                       description="Grass fringe", output_type=unreal.CustomMaterialOutputType.CMOT_FLOAT1)
        pin = unreal.CustomInput()
        pin.set_editor_property("input_name", "Coverage")
        opacity.set_editor_property("inputs", [pin])
        opacity.set_editor_property("code", """
float a = Coverage * 1.5;
bool fringe = a >= 100.0 / 255.0 && a < 1.0;
#if PIXELSHADER
// Fully covered texels are already in the masked pass. Zero alpha alone
// still runs per-pixel lighting and the directional shadow filter.
if (!fringe) discard;
#endif
return fringe ? a : 0;
""")
        if not mel.connect_material_expressions(diffuse, "A", opacity, "Coverage"):
            raise RuntimeError("Cannot connect PAL5 grass opacity")
        mel.connect_material_property(opacity, "", unreal.MaterialProperty.MP_OPACITY)
    else:
        # Retail grass_shadow.psh rejects raw alpha below 0.1 while the main
        # pass masks at 2/3. Scale the shadow-pass coverage so the shared
        # opacity-mask clip (2/3) lands at 0.1 during shadow rendering.
        mask = node(material, unreal.MaterialExpressionShadowReplace, -340, -180)
        shadow_alpha = node(material, unreal.MaterialExpressionMultiply, -640, -100,
                            const_b=(2.0 / 3.0) / 0.1)
        mel.connect_material_expressions(diffuse, "A", shadow_alpha, "A")
        mel.connect_material_expressions(diffuse, "A", mask, "Default")
        mel.connect_material_expressions(shadow_alpha, "", mask, "Shadow")
        mel.connect_material_property(mask, "", unreal.MaterialProperty.MP_OPACITY_MASK)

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


# 18588483..18588518, ordered by draw. Centers are relative to the line
# from projected sun (0) to viewport center (1). Diameters are at 1080p.
# The DDS files themselves are loaded from the player's installation.
FLARE_QUADS = [
    ("Glow",  0.00,  192, 0xFFB38000),
    ("Glow",  0.05,  402, 0x80B38000),
    ("RingA", 0.40,  172, 0x33FF8000),
    ("RingC", 0.50,  288, 0x3399CC00),
    ("Halo",  0.63,  480, 0x408080CC),
    ("RingA", 0.90,  288, 0x33FFFF80),
    ("Halo",  1.10,  422, 0x4DB30000),
    ("RingB", 1.25,  556, 0x33FFFF99),
    ("RingA", 1.30,  864, 0x1AFFB300),
    ("RingC", 1.50, 1248, 0x1AFF8000),
    ("RingB", 1.80, 1190, 0x33FFB300),
    ("Halo",  2.30, 2304, 0x33808000),
]


def flare_quads():
    # Emit static sampler references for mobile. Each tap is level 0 because
    # every quad is larger than the source image at the reference resolution.
    blocks = []
    for texture, ratio, diameter, argb in FLARE_QUADS:
        r, g, b, a = [(argb >> shift) & 255 for shift in (16, 8, 0, 24)]
        alpha = "1.0" if texture == "RingB" else "sampled.a"  # RingB is X8R8G8B8.
        blocks.append(f"""
{{
    float2 localUV = 0.5 + (pixel - floor(lerp(sunPixel, halfScreen, {ratio}))) / {diameter}.0;
    [branch] if (all(abs(localUV - 0.5) < 0.5))
    {{
        float4 sampled = Texture2DSampleLevel({texture}, {texture}Sampler, localUV, 0);
        float alpha = {alpha} * ({a}.0 / 255.0);
        if (alpha >= 10.0 / 255.0)
            glare += sampled.rgb * (float3({r}, {g}, {b}) / 255.0) * alpha;
    }}
}}
""")
    return "".join(blocks)


def scatter_material(name):
    """Radial sky scattering in the same post-tonemap space as the retail composite."""
    material = get_or_create(name)
    mel = unreal.MaterialEditingLibrary
    material.set_editor_property("material_domain", unreal.MaterialDomain.MD_POST_PROCESS)
    material.set_editor_property("blendable_location",
                                 unreal.BlendableLocation.BL_SCENE_COLOR_AFTER_TONEMAPPING)
    source = node(material, unreal.MaterialExpressionSceneTexture, -870, -390,
                  scene_texture_id=unreal.SceneTextureId.PPI_POST_PROCESS_INPUT0)
    depth = node(material, unreal.MaterialExpressionSceneTexture, -870, -190,
                 scene_texture_id=unreal.SceneTextureId.PPI_SCENE_DEPTH)
    sun = node(material, unreal.MaterialExpressionVectorParameter, -870, 0, parameter_name="SunDirection")
    power = node(material, unreal.MaterialExpressionScalarParameter, -870, 190,
                 parameter_name="ScatterExposure", default_value=0.03)
    distance = node(material, unreal.MaterialExpressionScalarParameter, -870, 330,
                    parameter_name="SkyDistance", default_value=3600)
    strength = node(material, unreal.MaterialExpressionScalarParameter, -870, 500,
                    parameter_name="FlareStrength", default_value=0)
    gain = node(material, unreal.MaterialExpressionVectorParameter, -870, -830,
                parameter_name="GlowGain", default_value=unreal.LinearColor(0, 0, 0, 0))
    threshold = node(material, unreal.MaterialExpressionVectorParameter, -870, -610,
                     parameter_name="GlowThreshold", default_value=unreal.LinearColor(0, 0, 0, 0))
    pins = {"Source": (source, ""), "ZBuffer": (depth, ""), "Sun": (sun, "RGB"),
            "Gain": (gain, "RGB"), "Radius": (gain, "A"), "Threshold": (threshold, "RGB"),
            "Power": (power, ""), "SkyRange": (distance, ""), "Flare": (strength, "")}
    for i, parameter in enumerate(["SunDisc", "Glow", "Halo", "RingA", "RingB", "RingC"]):
        tex = node(material, unreal.MaterialExpressionTextureObjectParameter, -870, 680 + i * 180,
                   parameter_name=parameter, texture=unreal.load_asset(WHITE_TEXTURE))
        pins[parameter] = (tex, "")
    result = custom_expression(material, -300, 0, "Sky scattering and lens flare", pins, """
float2 uv = GetViewportUV(Parameters);
float3 color = Source.rgb;
// ENV glow is a separate additive pass after HDR and before light shafts.
// Approximate the small blurred buffer with four filtered taps and the centre.
[branch] if (Radius > 0)
{
    float3 glow = max(color - Threshold, 0) * 4;
    [unroll]
    for (int j = 0; j < 4; ++j)
    {
        float2 offset = float2((j & 1) ? 1 : -1, (j & 2) ? 1 : -1) * Radius;
        float2 glowUV = ViewportUVToSceneTextureUV(saturate(uv + offset), PPI_PostProcessInput0);
        float3 sampleRGB = SceneTextureLookup(Parameters, glowUV, PPI_PostProcessInput0, true).rgb;
        glow += max(sampleRGB - Threshold, 0);
    }
    color += glow * (Gain / max(1 - Threshold, 1.0 / 255.0)) / 8;
}
float4 projected = mul(float4(Sun, 0), ResolvedView.TranslatedWorldToClip);
if (projected.w <= 0) return color;
float2 sunUV = 0.5 + 0.5 * float2(projected.x, -projected.y) / projected.w;
float2 origin = saturate(sunUV);
// Original: 80 steps of density 0.5/128 at quarter resolution. Integrate
// the 0.99 decay over groups of five samples. Reuse scene depth for sky
// visibility in place of redrawing a sky-only render target.
float2 delta = (origin - uv) * (0.5 / 128.0);
float3 sum = Source.rgb * step(SkyRange, ZBuffer.r);
float attenuation = 0.15 * (1 - pow(0.99, 5)) / 0.01;
[unroll]
for (int i = 0; i < 16; ++i)
{
    float2 tap = uv + (5 * i + 3) * delta;
    float2 depthUV = ViewportUVToSceneTextureUV(tap, PPI_SceneDepth);
    float z = SceneTextureLookup(Parameters, depthUV, PPI_SceneDepth, false).r;
    float2 colorUV = ViewportUVToSceneTextureUV(tap, PPI_PostProcessInput0);
    float3 rgb = SceneTextureLookup(Parameters, colorUV, PPI_PostProcessInput0, true).rgb;
    sum += rgb * (attenuation * step(SkyRange, z));
    attenuation *= pow(0.99, 5);
}
color += sum * Power;
// Flare positions use the unclamped projection. The scatter can still
// illuminate the sky when the sun is outside the frame.
[branch] if (Flare <= 0 || any(abs(sunUV - 0.5) >= 0.5)) return color;
// Mobile base-pass permutations do not declare PostProcessOutput_ViewportSize.
// Use the input view aspect for the same 1080-high reference coordinates.
float2 viewSize = GetSceneTextureViewSize(PPI_PostProcessInput0).xy;
float2 screen = viewSize * (1080.0 / max(viewSize.y, 1.0));
float2 pixel = uv * screen;
float2 halfScreen = screen * 0.5;
float2 sunPixel = floor(sunUV * screen);
float edge = saturate(min(halfScreen.x - abs(sunPixel.x - halfScreen.x),
                          halfScreen.y - abs(sunPixel.y - halfScreen.y)) / 28.0);
// Estimate coverage of the source, not of each ghost. Foreground geometry
// can hide the disc while the lens reflections cross the entire image.
float visibility = 0;
[unroll]
for (int y = -1; y <= 1; ++y)
{
    [unroll]
    for (int x = -1; x <= 1; ++x)
    {
        float2 probe = saturate(sunUV + float2(x, y) * 24.0 / screen);
        float2 probeUV = ViewportUVToSceneTextureUV(probe, PPI_SceneDepth);
        visibility += step(SkyRange, SceneTextureLookup(Parameters, probeUV, PPI_SceneDepth, false).r);
    }
}
float2 discUV = 0.5 + (pixel - sunPixel) / 224.0;
[branch] if (ZBuffer.r >= SkyRange && all(abs(discUV - 0.5) < 0.5))
{
    float4 disc = Texture2DSampleLevel(SunDisc, SunDiscSampler, discUV, 0);
    color = lerp(color, disc.rgb * 1.4, disc.a * Flare * edge);
}
[branch] if (visibility == 0) return color;
float3 glare = 0;
""" + flare_quads() + """
return color + glare * (Flare * edge * visibility / 9.0);
""")
    if not mel.connect_material_property(result, "", unreal.MaterialProperty.MP_EMISSIVE_COLOR):
        raise RuntimeError("Cannot connect PAL5 scatter")
    if not unreal.EditorAssetLibrary.save_loaded_asset(material):
        raise RuntimeError(f"Cannot save material {DIRECTORY}/{name}")


def beam_material(name):
    material = get_or_create(name)
    mel = unreal.MaterialEditingLibrary
    material.set_editor_property("shading_model", unreal.MaterialShadingModel.MSM_UNLIT)
    material.set_editor_property("blend_mode", unreal.BlendMode.BLEND_ADDITIVE)
    material.set_editor_property("two_sided", True)
    texture = node(material, unreal.MaterialExpressionTextureSampleParameter2D, -770, -180,
                   parameter_name="Diffuse", texture=unreal.load_asset(WHITE_TEXTURE))
    vertex = node(material, unreal.MaterialExpressionVertexColor, -770, 140)
    opacity = node(material, unreal.MaterialExpressionMultiply, -390, 90)
    mel.connect_material_expressions(texture, "A", opacity, "A")
    mel.connect_material_expressions(vertex, "A", opacity, "B")
    mel.connect_material_property(opacity, "", unreal.MaterialProperty.MP_OPACITY)
    energy = node(material, unreal.MaterialExpressionMultiply, -350, -200, const_b=0.5)
    mel.connect_material_expressions(texture, "RGB", energy, "A")
    mel.connect_material_property(energy, "", unreal.MaterialProperty.MP_EMISSIVE_COLOR)
    if not unreal.EditorAssetLibrary.save_loaded_asset(material):
        raise RuntimeError(f"Cannot save material {DIRECTORY}/{name}")


def falls_material(name, spray=False, title=False, scan=False):
    material = get_or_create(name)
    mel = unreal.MaterialEditingLibrary
    material.set_editor_property("shading_model", unreal.MaterialShadingModel.MSM_UNLIT)
    material.set_editor_property("blend_mode", unreal.BlendMode.BLEND_ADDITIVE if spray or scan
                                 else unreal.BlendMode.BLEND_TRANSLUCENT)
    material.set_editor_property("two_sided", not title or scan)
    texture = node(material, unreal.MaterialExpressionTextureSampleParameter2D, -420, -200,
                   parameter_name="Diffuse", texture=unreal.load_asset(WHITE_TEXTURE))
    time = node(material, unreal.MaterialExpressionTime, -1160, -220)
    uv = [node(material, unreal.MaterialExpressionTextureCoordinate, -1160, 160 * i,
               coordinate_index=i) for i in range(4 if spray else 3 if scan else 2)]
    vertex = node(material, unreal.MaterialExpressionVertexColor, -800, 600)
    if spray:
        # One immutable quad per particle. Grow, advect and face the camera
        # in the vertex shader. Collapse the card at the lifetime boundary.
        offset = custom_expression(material, -540, 290, "Spray billboard", {
            "UV": (uv[0], ""), "Cycle": (uv[1], ""), "SizeRange": (uv[2], ""),
            "Motion": (uv[3], ""), "Seconds": (time, "")
        }, """
float life = frac(Cycle.x + Seconds / Cycle.y);
float age = life * Cycle.y;
float2 corner = UV - 0.5;
float size = lerp(SizeRange.x, SizeRange.y, life) * saturate(min(life * 12, (1-life) * 6));
float3 billboard = corner.x * ResolvedView.ViewRight - corner.y * ResolvedView.ViewUp;
return billboard * size - float3(0, corner.x, -corner.y)
     + float3(0, 0, age * (Motion.x + 0.5 * Motion.y * age));
""")
        mel.connect_material_property(offset, "", unreal.MaterialProperty.MP_WORLD_POSITION_OFFSET)
    else:
        speed = node(material, unreal.MaterialExpressionMultiply, -930, -190)
        mel.connect_material_expressions(time, "", speed, "A")
        mel.connect_material_expressions(uv[1], "", speed, "B")
        offset = speed
        if not title:
            # The flow vector is constant per water card. Wrap only the
            # translation so base UV derivatives stay continuous.
            material.set_editor_property("float_precision_mode", unreal.MaterialFloatPrecisionMode.MFPM_FULL)
            offset = node(material, unreal.MaterialExpressionFrac, -790, -120)
            mel.connect_material_expressions(speed, "", offset, "")
        scroll = node(material, unreal.MaterialExpressionAdd, -670, -200)
        mel.connect_material_expressions(uv[0], "", scroll, "A")
        mel.connect_material_expressions(offset, "", scroll, "B")
        mel.connect_material_expressions(scroll, "", texture, "UVs")
    if scan:
        # duluv: the moving radial sheet masks a stationary second UV set.
        stars = node(material, unreal.MaterialExpressionTextureSampleParameter2D, -410, 240,
                     parameter_name="Stars", texture=unreal.load_asset(WHITE_TEXTURE))
        mel.connect_material_expressions(uv[2], "", stars, "UVs")
    opacity = node(material, unreal.MaterialExpressionMultiply, -100, 20)
    mel.connect_material_expressions(texture, "A", opacity, "A")
    mel.connect_material_expressions(stars if scan else vertex, "A", opacity, "B")
    mel.connect_material_property(opacity, "", unreal.MaterialProperty.MP_OPACITY)
    if title:
        energy = node(material, unreal.MaterialExpressionMultiply, -90, -260)
        mel.connect_material_expressions(stars if scan else texture, "RGB", energy, "A")
        mel.connect_material_expressions(vertex, "", energy, "B")
    else:
        # The original accumulates smoke in display space. Compensate for
        # additive blending in linear space before the UE filmic shoulder.
        energy = custom_expression(material, -90, -260, "Water light", {"Texel": (texture, "RGB")},
                                   "return Texel * float3(2.7, 3.8, 4.2);" if spray
                                   else "return Texel * float3(1.1, 1.32, 1.4);")
    mel.connect_material_property(energy, "", unreal.MaterialProperty.MP_EMISSIVE_COLOR)
    if not unreal.EditorAssetLibrary.save_loaded_asset(material):
        raise RuntimeError(f"Cannot save material {DIRECTORY}/{name}")


def water_material(name):
    material = get_or_create(name)
    # A half-precision clock steps by 0.25 s after 512 s. Keep the wave
    # clock and sampled UVs at full precision on mobile.
    material.set_editor_property("float_precision_mode", unreal.MaterialFloatPrecisionMode.MFPM_FULL)
    mel = unreal.MaterialEditingLibrary
    material.set_editor_property("shading_model", unreal.MaterialShadingModel.MSM_UNLIT)
    material.set_editor_property("blend_mode", unreal.BlendMode.BLEND_TRANSLUCENT)
    material.set_editor_property("two_sided", True)
    waves = node(material, unreal.MaterialExpressionTextureObjectParameter, -970, -560,
                 parameter_name="Waves", texture=unreal.load_asset(WHITE_TEXTURE))
    uv = node(material, unreal.MaterialExpressionTextureCoordinate, -970, -380)
    time = node(material, unreal.MaterialExpressionTime, -970, -260)
    depth = node(material, unreal.MaterialExpressionPixelDepth, -970, -130)
    water = node(material, unreal.MaterialExpressionVectorParameter, -970, 20,
                 parameter_name="WaterTint", default_value=unreal.LinearColor(1, 1, 1, 1))
    wave = node(material, unreal.MaterialExpressionVectorParameter, -970, 190,
                parameter_name="WaveColor", default_value=unreal.LinearColor(0.2, 0.2, 0.3, 1))
    params = node(material, unreal.MaterialExpressionVectorParameter, -970, 370,
                  parameter_name="WaveParams", default_value=unreal.LinearColor(0.008, 0.12, 1, 1))
    distance = node(material, unreal.MaterialExpressionScalarParameter, -970, 550,
                    parameter_name="TransScale", default_value=180)
    # waterX2 uses local grid coordinates and clip W. Use transmission of
    # the existing scene color until separate reflection/refraction RTs exist.
    transmission = node(material, unreal.MaterialExpressionDivide, -610, 520)
    mel.connect_material_expressions(distance, "", transmission, "A")
    mel.connect_material_expressions(depth, "", transmission, "B")
    limited = node(material, unreal.MaterialExpressionSaturate, -440, 520)
    mel.connect_material_expressions(transmission, "", limited, "")
    opacity = node(material, unreal.MaterialExpressionLinearInterpolate, -190, 510,
                   const_a=1.0, const_b=0.48)
    mel.connect_material_expressions(limited, "", opacity, "Alpha")
    mel.connect_material_property(opacity, "", unreal.MaterialProperty.MP_OPACITY)
    color = custom_expression(material, -350, -200, "PAL5 pond waves and transmission", {
        "Waves": (waves, ""), "UV": (uv, ""), "Seconds": (time, ""),
        "Tint": (water, "RGB"), "Foam": (wave, "RGB"), "Settings": (params, "RGB"),
    }, """
// Wrap by whole texture repeats, not elapsed seconds. A 100-second
// reset jumps when the map's WaveScroll * 100 is not an integer.
float phase = frac(Seconds * Settings.x);
float3 n = Texture2DSample(Waves, WavesSampler, UV + float2(phase * 2, 0)).rgb;
n += Texture2DSample(Waves, WavesSampler, UV * 2 + float2(phase * 4, 0)).rgb;
n += Texture2DSample(Waves, WavesSampler, UV * 4 + float2(phase * 2, 0)).rgb;
n += Texture2DSample(Waves, WavesSampler, UV * 8 + float2(phase, 0)).rgb;
n = n * 0.5 - 1;
float up = saturate(n.z * rsqrt(max(dot(n,n), 0.00001)));
float crest = pow(up * up, 512) * (0.2 + 1.8 * Settings.y) * (1 + 25 * saturate(Settings.y - 0.05));
float3 deep = Tint * float3(0, 0.10, 0.125);
float3 reflection = Foam * (float3(0.45, 0.66, 0.51) + 0.35 * n.x * Settings.z);
float3 rgb = deep + reflection + Foam * crest * Settings.z;
return rgb * rgb;
""")
    mel.connect_material_property(color, "", unreal.MaterialProperty.MP_EMISSIVE_COLOR)
    if not unreal.EditorAssetLibrary.save_loaded_asset(material):
        raise RuntimeError(f"Cannot save material {DIRECTORY}/{name}")


def title_reveal(name):
    # Draw 2500634: the first sheet encodes reveal order in alpha. The
    # second supplies the silhouette. Only the threshold changes per frame.
    material = get_or_create(name)
    mel = unreal.MaterialEditingLibrary
    material.set_editor_property("material_domain", unreal.MaterialDomain.MD_UI)
    material.set_editor_property("blend_mode", unreal.BlendMode.BLEND_TRANSLUCENT)
    sheet, mask = [node(material, unreal.MaterialExpressionTextureSampleParameter2D,
                        -850, y, parameter_name=key, texture=unreal.load_asset(WHITE_TEXTURE))
                   for key, y in (("Sheet", -240), ("Silhouette", 80))]
    threshold = node(material, unreal.MaterialExpressionScalarParameter, -850, 420,
                     parameter_name="Threshold", default_value=1.0)
    reveal = custom_expression(material, -400, 200, "Reveal", {
        "OrderAlpha": (sheet, "A"), "MaskAlpha": (mask, "A"), "Threshold": (threshold, "")
    }, "return saturate((OrderAlpha - Threshold) * 3.0) * MaskAlpha;")
    reveal.set_editor_property("output_type", unreal.CustomMaterialOutputType.CMOT_FLOAT1)
    mel.connect_material_property(sheet, "RGB", unreal.MaterialProperty.MP_EMISSIVE_COLOR)
    mel.connect_material_property(reveal, "", unreal.MaterialProperty.MP_OPACITY)
    if not unreal.EditorAssetLibrary.save_loaded_asset(material):
        raise RuntimeError(f"Cannot save material {DIRECTORY}/{name}")


def effect_material(name, additive=True):
    """Per-component SETable effect model: scrolled diffuse, tint and alpha."""
    material = get_or_create(name)
    mel = unreal.MaterialEditingLibrary
    material.set_editor_property("shading_model", unreal.MaterialShadingModel.MSM_UNLIT)
    material.set_editor_property("blend_mode",
                                 unreal.BlendMode.BLEND_ADDITIVE if additive
                                 else unreal.BlendMode.BLEND_TRANSLUCENT)
    material.set_editor_property("two_sided", True)
    texture = node(material, unreal.MaterialExpressionTextureSampleParameter2D, -820, -220,
                   parameter_name="Diffuse", texture=unreal.load_asset(WHITE_TEXTURE))
    tint = node(material, unreal.MaterialExpressionVectorParameter, -820, 120,
                parameter_name="Tint", default_value=unreal.LinearColor(1, 1, 1, 1))
    scroll = node(material, unreal.MaterialExpressionVectorParameter, -1160, 420,
                  parameter_name="Scroll", default_value=unreal.LinearColor(0, 0, 0, 0))
    seconds = node(material, unreal.MaterialExpressionTime, -1160, 620)
    uv = node(material, unreal.MaterialExpressionTextureCoordinate, -1160, 760, coordinate_index=0)
    coords = custom_expression(material, -560, 280, "Effect UV scroll", {
        "UV": (uv, ""), "Scroll": (scroll, "RGB"), "Seconds": (seconds, "")
    }, "return UV + Scroll.xy * Seconds;")
    coords.set_editor_property("output_type", unreal.CustomMaterialOutputType.CMOT_FLOAT2)
    mel.connect_material_expressions(coords, "", texture, "UVs")
    opacity = node(material, unreal.MaterialExpressionMultiply, -300, 80)
    mel.connect_material_expressions(texture, "A", opacity, "A")
    mel.connect_material_expressions(tint, "A", opacity, "B")
    mel.connect_material_property(opacity, "", unreal.MaterialProperty.MP_OPACITY)
    energy = custom_expression(material, -300, -220, "Effect tinted colour", {
        "Texel": (texture, "RGB"), "Tint": (tint, "RGB")
    }, "return Texel * Tint;")
    mel.connect_material_property(energy, "", unreal.MaterialProperty.MP_EMISSIVE_COLOR)
    if not unreal.EditorAssetLibrary.save_loaded_asset(material):
        raise RuntimeError("Cannot save material " + DIRECTORY + "/" + name)


GENERATORS = {
    "M_Pal5Actor": (actor_material, {}),
    "M_Pal5ActorEdge": (actor_material, {"edge": True}),
    "M_Pal5TitleReveal": (title_reveal, {}),
    "M_Pal5Surface": (surface, {}),
    "M_Pal5Masked": (surface, {"masked": True}),
    "M_Pal5Trans": (surface, {"translucent": True}),
    "M_Pal5Effect": (effect_material, {"additive": True}),
    "M_Pal5EffectAlpha": (effect_material, {"additive": False}),
    "M_Pal5Sky": (surface, {"sky": True}),
    "M_Pal5SurfaceLit": (surface_lit, {}),
    "M_Pal5MaskedLit": (surface_lit, {"masked": True}),
    "M_Pal5SurfaceLitNormal": (surface_normal, {}),
    "M_Pal5MaskedLitNormal": (surface_normal, {"masked": True}),
    "M_Pal5Scatter": (scatter_material, {}),
    "M_Pal5Beam": (beam_material, {}),
    "M_Pal5TitleFlow": (falls_material, {"title": True}),
    "M_Pal5TitleScan": (falls_material, {"title": True, "scan": True}),
    "M_Pal5Falls": (falls_material, {}),
    "M_Pal5Spray": (falls_material, {"spray": True}),
    "M_Pal5Water": (water_material, {}),
    "M_Pal5TerrainSplat": (terrain_splat, {}),
    "M_Pal5Grass": (grass_material, {}),
    "M_Pal5GrassEdge": (grass_material, {"edge": True}),
    "M_Pal5Tree": (tree_material, {}),
}

env_names = os.environ.get("PAL5_MATERIAL_NAMES", "")
if env_names:
    requested = [name.strip() for name in env_names.split(",") if name.strip()]
elif len(sys.argv) > 1:
    requested = sys.argv[1:]
else:
    requested = list(GENERATORS)
for asset_name in requested:
    generate, options = GENERATORS[asset_name]
    generate(asset_name, **options)
    unreal.log(f"Saved PAL5 material {asset_name}")

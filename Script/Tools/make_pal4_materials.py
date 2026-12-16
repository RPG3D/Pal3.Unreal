"""Build the UE material assets used by the PAL4 RenderWare adapter."""

import unreal


DIRECTORY = "/Game/PAL4/Materials"
WHITE_TEXTURE = "/Engine/EngineResources/WhiteSquareTexture.WhiteSquareTexture"
COLOR_CODE = """
float3 diffuseCode = lerp(Diffuse * 12.92, 1.055 * pow(max(Diffuse, 0), 1.0 / 2.4) - 0.055,
                          step(0.0031308, Diffuse));
float3 lightmapCode = lerp(Lightmap * 12.92, 1.055 * pow(max(Lightmap, 0), 1.0 / 2.4) - 0.055,
                           step(0.0031308, Lightmap));
// The original BSP pixel shader adds Brightness times the diffuse-lightmap product.
float3 baked = lightmapCode * (1.0 + Brightness);
float3 displayColor = saturate(diffuseCode * lerp(1.0, baked * Tint, LightmapEnabled));
return lerp(displayColor / 12.92, pow((displayColor + 0.055) / 1.055, 2.4), step(0.04045, displayColor));
"""


def build(name, masked=False, translucent=False, two_sided_translucency=False):
    mel = unreal.MaterialEditingLibrary
    path = f"{DIRECTORY}/{name}"
    material = unreal.load_asset(path) if unreal.EditorAssetLibrary.does_asset_exist(path) else None
    if material is None:
        tools = unreal.AssetToolsHelpers.get_asset_tools()
        material = tools.create_asset(name, DIRECTORY, unreal.Material, unreal.MaterialFactoryNew())
    else:
        mel.delete_all_material_expressions(material)
    if material is None:
        raise RuntimeError(f"Cannot create material {path}")

    material.set_editor_property("shading_model", unreal.MaterialShadingModel.MSM_UNLIT)
    blend = (unreal.BlendMode.BLEND_TRANSLUCENT if translucent
             else unreal.BlendMode.BLEND_MASKED if masked
             else unreal.BlendMode.BLEND_OPAQUE)
    material.set_editor_property("blend_mode", blend)
    material.set_editor_property("two_sided", masked or two_sided_translucency)
    material.set_editor_property("opacity_mask_clip_value", 0.5)

    def node(kind, x, y, **properties):
        expression = mel.create_material_expression(material, kind, x, y)
        for key, value in properties.items():
            expression.set_editor_property(key, value)
        return expression

    white = unreal.load_asset(WHITE_TEXTURE)
    if white is None:
        raise RuntimeError("Cannot load the engine white texture.")
    diffuse = node(unreal.MaterialExpressionTextureSampleParameter2D, -600, -250,
                   parameter_name="Diffuse", texture=white)
    if two_sided_translucency:
        # Menu clouds and water share the same authored UVA transform.
        # The identity default keeps flipbooks and unanimated sections intact.
        uv = node(unreal.MaterialExpressionTextureCoordinate, -1490, -380, coordinate_index=0)
        scale = node(unreal.MaterialExpressionVectorParameter, -1490, -250,
                     parameter_name="UvScale", default_value=unreal.LinearColor(1, 1, 0, 0))
        offset = node(unreal.MaterialExpressionVectorParameter, -1490, -70,
                      parameter_name="UvOffset", default_value=unreal.LinearColor(0, 0, 0, 0))
        scaled = node(unreal.MaterialExpressionMultiply, -1050, -380)
        flow = node(unreal.MaterialExpressionAdd, -860, -380)
        for source, target, y in ((scale, scaled, -240), (offset, flow, -70)):
            mask = node(unreal.MaterialExpressionComponentMask, -1240, y, r=True, g=True)
            if not mel.connect_material_expressions(source, "", mask, "") or not mel.connect_material_expressions(mask, "", target, "B"):
                raise RuntimeError("Cannot connect PAL4 UVA parameter")
        if not (mel.connect_material_expressions(uv, "", scaled, "A")
                and mel.connect_material_expressions(scaled, "", flow, "A")
                and mel.connect_material_expressions(flow, "", diffuse, "UVs")):
            raise RuntimeError("Cannot connect PAL4 UVA transform")
    lightmap = node(unreal.MaterialExpressionTextureSampleParameter2D, -600, 0,
                    parameter_name="Lightmap", texture=white)
    uv1 = node(unreal.MaterialExpressionTextureCoordinate, -800, 0, coordinate_index=1)
    mel.connect_material_expressions(uv1, "", lightmap, "UVs")
    use_lightmap = node(unreal.MaterialExpressionScalarParameter, -600, 250,
                       parameter_name="LightmapEnabled", default_value=0.0)
    brightness = node(unreal.MaterialExpressionScalarParameter, -600, 350,
                      parameter_name="LightmapBrightness", default_value=0.3)
    tint = node(unreal.MaterialExpressionVectorParameter, -600, 450,
                parameter_name="LightmapTint", default_value=unreal.LinearColor(1.0, 1.0, 1.0, 1.0))

    sources = [("Diffuse", diffuse, "RGB"), ("Lightmap", lightmap, "RGB"),
               ("LightmapEnabled", use_lightmap, ""), ("Brightness", brightness, ""), ("Tint", tint, "RGB")]
    inputs = []
    for label, _, _ in sources:
        entry = unreal.CustomInput()
        entry.set_editor_property("input_name", label)
        inputs.append(entry)
    color = node(unreal.MaterialExpressionCustom, -180, 0,
                 code=COLOR_CODE, description="PAL4 baked display color", inputs=inputs,
                 output_type=unreal.CustomMaterialOutputType.CMOT_FLOAT3)
    for label, source, output in sources:
        if not mel.connect_material_expressions(source, output, color, label):
            raise RuntimeError(f"Cannot connect PAL4 color input {label}")
    mel.connect_material_property(color, "", unreal.MaterialProperty.MP_EMISSIVE_COLOR)
    if masked:
        mel.connect_material_property(diffuse, "A", unreal.MaterialProperty.MP_OPACITY_MASK)
    elif translucent:
        if two_sided_translucency:
            mel.connect_material_property(diffuse, "A", unreal.MaterialProperty.MP_OPACITY)
        else:
            material.set_editor_property("translucency_pass", unreal.MaterialTranslucencyPass.MTP_BEFORE_DOF)
            # PAL4 blended these surfaces in display space. Approximate the
            # opacity of light surfaces over a darker background in UE's linear pass.
            opacity = node(unreal.MaterialExpressionMultiply, -180, 220)
            mel.connect_material_expressions(diffuse, "A", opacity, "A")
            mel.connect_material_expressions(diffuse, "A", opacity, "B")
            mel.connect_material_property(opacity, "", unreal.MaterialProperty.MP_OPACITY)

    if not unreal.EditorAssetLibrary.save_loaded_asset(material):
        raise RuntimeError(f"Cannot save material {path}")


build("M_Pal4Surface")
build("M_Pal4Surface_Masked", masked=True)
build("M_Pal4Surface_Trans", translucent=True, two_sided_translucency=True)
# RenderWare culls backfaces, including on shells with duplicated opposite-facing triangles.
build("M_Pal4Surface_TransCulled", translucent=True)


def build_water():
    """Translucent water overlay: PAL4's white water textures get a cool tint
    and slightly reduced opacity so the waterfall reads as water instead of a
    flat white curtain (tint/opacity remain instance parameters)."""
    mel = unreal.MaterialEditingLibrary
    name = "M_Pal4Surface_Water"
    path = f"{DIRECTORY}/{name}"
    material = unreal.load_asset(path) if unreal.EditorAssetLibrary.does_asset_exist(path) else None
    if material is None:
        material = unreal.AssetToolsHelpers.get_asset_tools().create_asset(
            name, DIRECTORY, unreal.Material, unreal.MaterialFactoryNew())
    else:
        mel.delete_all_material_expressions(material)
    if material is None:
        raise RuntimeError(f"Cannot create material {path}")

    material.set_editor_property("shading_model", unreal.MaterialShadingModel.MSM_UNLIT)
    material.set_editor_property("blend_mode", unreal.BlendMode.BLEND_TRANSLUCENT)
    material.set_editor_property("two_sided", True)

    def node(kind, x, y, **properties):
        expression = mel.create_material_expression(material, kind, x, y)
        for key, value in properties.items():
            expression.set_editor_property(key, value)
        return expression

    white = unreal.load_asset(WHITE_TEXTURE)
    if white is None:
        raise RuntimeError("Cannot load the engine white texture.")
    diffuse = node(unreal.MaterialExpressionTextureSampleParameter2D, -700, -250,
                   parameter_name="Diffuse", texture=white)
    tint = node(unreal.MaterialExpressionVectorParameter, -700, 100,
                parameter_name="WaterTint", default_value=unreal.LinearColor(0.72, 0.85, 1.0, 1.0))
    opacity = node(unreal.MaterialExpressionScalarParameter, -700, 250,
                   parameter_name="WaterOpacity", default_value=0.75)
    color = node(unreal.MaterialExpressionMultiply, -350, -250)
    alpha = node(unreal.MaterialExpressionMultiply, -350, 100)
    mel.connect_material_expressions(diffuse, "RGB", color, "A")
    mel.connect_material_expressions(tint, "", color, "B")
    mel.connect_material_expressions(diffuse, "A", alpha, "A")
    mel.connect_material_expressions(opacity, "", alpha, "B")
    mel.connect_material_property(color, "", unreal.MaterialProperty.MP_EMISSIVE_COLOR)
    mel.connect_material_property(alpha, "", unreal.MaterialProperty.MP_OPACITY)

    if not unreal.EditorAssetLibrary.save_loaded_asset(material):
        raise RuntimeError(f"Cannot save material {path}")


build_water()
unreal.log("PAL4 RenderWare materials saved")

"""Create missing PAL4 effect materials without replacing existing assets."""
import unreal


def create(name, blend):
    path = "/Game/PAL4/Materials/" + name
    if unreal.EditorAssetLibrary.does_asset_exist(path):
        unreal.log("Keeping existing " + path)
        return
    material = unreal.AssetToolsHelpers.get_asset_tools().create_asset(
        name, "/Game/PAL4/Materials", unreal.Material, unreal.MaterialFactoryNew())
    if material is None:
        raise RuntimeError("Cannot create " + name)
    material.set_editor_property("shading_model", unreal.MaterialShadingModel.MSM_UNLIT)
    material.set_editor_property("blend_mode", blend)
    material.set_editor_property("two_sided", True)
    mel = unreal.MaterialEditingLibrary
    texture = mel.create_material_expression(material, unreal.MaterialExpressionTextureSampleParameter2D, -600, -180)
    texture.set_editor_property("parameter_name", "Diffuse")
    texture.set_editor_property("texture", unreal.load_asset("/Engine/EngineResources/WhiteSquareTexture"))
    vertex = mel.create_material_expression(material, unreal.MaterialExpressionVertexColor, -600, 120)
    rgb = mel.create_material_expression(material, unreal.MaterialExpressionMultiply, -280, -160)
    alpha = mel.create_material_expression(material, unreal.MaterialExpressionMultiply, -280, 100)
    alpha_property = unreal.MaterialProperty.MP_OPACITY_MASK if blend == unreal.BlendMode.BLEND_MASKED else unreal.MaterialProperty.MP_OPACITY
    links = [
        mel.connect_material_expressions(texture, "RGB", rgb, "A"),
        mel.connect_material_expressions(vertex, "", rgb, "B"),
        mel.connect_material_expressions(texture, "A", alpha, "A"),
        mel.connect_material_expressions(vertex, "A", alpha, "B"),
        mel.connect_material_property(rgb, "", unreal.MaterialProperty.MP_EMISSIVE_COLOR),
        mel.connect_material_property(alpha, "", alpha_property),
    ]
    if not all(links):
        raise RuntimeError("Cannot connect " + name)
    errors = mel.recompile_material(material)
    if errors:
        raise RuntimeError(name + " shader failed: " + str(errors))
    if not unreal.EditorAssetLibrary.save_loaded_asset(material):
        raise RuntimeError("Cannot save " + name)


create("M_Pal4Effect", unreal.BlendMode.BLEND_ADDITIVE)
create("M_Pal4Effect_Clump", unreal.BlendMode.BLEND_MASKED)
create("M_Pal4Effect_Alpha", unreal.BlendMode.BLEND_TRANSLUCENT)

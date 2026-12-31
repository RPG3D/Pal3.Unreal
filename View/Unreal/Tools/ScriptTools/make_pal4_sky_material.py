import unreal
import os
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from pal4_material_uv import connect_uv

DIRECTORY = "/Game/PAL4/Materials"
NAME = "M_Pal4Surface_Sky"
PATH = f"{DIRECTORY}/{NAME}"
WHITE = "/Engine/EngineResources/WhiteSquareTexture"

mel = unreal.MaterialEditingLibrary
material = unreal.load_asset(PATH) if unreal.EditorAssetLibrary.does_asset_exist(PATH) else None
if material is None:
    material = unreal.AssetToolsHelpers.get_asset_tools().create_asset(
        NAME, DIRECTORY, unreal.Material, unreal.MaterialFactoryNew())
else:
    mel.delete_all_material_expressions(material)
if material is None:
    raise RuntimeError("Cannot create " + PATH)

material.set_editor_property("shading_model", unreal.MaterialShadingModel.MSM_UNLIT)
material.set_editor_property("blend_mode", unreal.BlendMode.BLEND_TRANSLUCENT)
material.set_editor_property("two_sided", True)
for prop in ("use_translucency_vertex_fog", "b_use_translucency_vertex_fog"):
    try:
        material.set_editor_property(prop, False)
        break
    except Exception as error:
        unreal.log_warning(f"{prop}: {error}")

diffuse = mel.create_material_expression(
    material, unreal.MaterialExpressionTextureSampleParameter2D, -500, 0)
diffuse.set_editor_property("parameter_name", "Diffuse")
diffuse.set_editor_property("texture", unreal.load_asset(WHITE))
connect_uv(material, diffuse)
mel.connect_material_property(diffuse, "RGB", unreal.MaterialProperty.MP_EMISSIVE_COLOR)
mel.connect_material_property(diffuse, "A", unreal.MaterialProperty.MP_OPACITY)
mel.recompile_material(material)
if not unreal.EditorAssetLibrary.save_loaded_asset(material):
    raise RuntimeError("Cannot save " + PATH)
unreal.log("PAL4 sky material ready: " + PATH)

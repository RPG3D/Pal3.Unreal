"""Enable particle-sprite material usage on the PAL4 effect materials.

The custom sprite vertex factory only receives shader permutations for
materials that advertise MATUSAGE_ParticleSprites. The existing procedural
path keeps working; this only adds the extra VF permutation.
"""
import unreal

MATERIALS = [
    "/Game/PAL4/Materials/M_Pal4Effect",
    "/Game/PAL4/Materials/M_Pal4Effect_Alpha",
]


def enable(path):
    material = unreal.load_asset(path)
    if material is None:
        raise RuntimeError("missing " + path)
    try:
        material.set_editor_property("used_with_particle_sprites", True)
    except Exception as error:
        unreal.log_warning("used_with_particle_sprites property unavailable: " + str(error))
        needs_recompile = unreal.MaterialEditingLibrary.set_material_usage(
            material, unreal.MaterialUsage.MATUSAGE_PARTICLE_SPRITES, True)
        if not needs_recompile:
            unreal.log_warning("SetMaterialUsage returned false for " + path)
    errors = unreal.MaterialEditingLibrary.recompile_material(material)
    if errors:
        raise RuntimeError(path + " shader failed: " + str(errors))
    if not unreal.EditorAssetLibrary.save_loaded_asset(material):
        raise RuntimeError("cannot save " + path)
    unreal.log("Enabled particle sprite usage on " + path)


for material_path in MATERIALS:
    enable(material_path)

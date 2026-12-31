# Regenerates the PAL3 opaque, masked, additive and translucent materials.
import unreal

MAT_DIR = "/Game/PAL3"
mel = unreal.MaterialEditingLibrary
tools = unreal.AssetToolsHelpers.get_asset_tools()


def add_sprite_alpha_override(mat, tex, opacity):
    # Pal3/Sprite forces sampled alpha to 1, even for 24-bit TGA decoders
    # that fill the unused alpha byte with 0. Other additive users keep
    # sampling texture alpha unless their material instance opts in.
    ignore_alpha = mel.create_material_expression(mat, unreal.MaterialExpressionScalarParameter, -950, 850)
    ignore_alpha.set_editor_property("parameter_name", "IgnoreTextureAlpha")
    ignore_alpha.set_editor_property("default_value", 0.0)
    alpha = mel.create_material_expression(mat, unreal.MaterialExpressionLinearInterpolate, -500, 650)
    alpha.set_editor_property("const_b", 1.0)
    if not (mel.connect_material_expressions(tex, "A", alpha, "A")
            and mel.connect_material_expressions(ignore_alpha, "", alpha, "Alpha")
            and mel.connect_material_expressions(alpha, "", opacity, "A")):
        raise RuntimeError("Cannot connect the sprite alpha override")


# The material collection is per world. Upload the .lgt once on scene load.
MAX_LIGHTS = 16
COLLECTION_NAME = "MPC_Pal3Lighting"


def lighting_collection():
    path = MAT_DIR + "/" + COLLECTION_NAME
    params = unreal.EditorAssetLibrary.load_asset(path) if unreal.EditorAssetLibrary.does_asset_exist(path) else None
    if params is None:
        params = tools.create_asset(COLLECTION_NAME, MAT_DIR, unreal.MaterialParameterCollection,
                                    unreal.MaterialParameterCollectionFactoryNew())
    names = ["Scene"] + [f"{prefix}{i}" for i in range(MAX_LIGHTS) for prefix in ("Pos", "Light")]
    names += [f"{prefix}{i}" for i in range(MAX_LIGHTS) for prefix in ("PropPos", "PropFlags")]
    vectors = list(params.get_editor_property("vector_parameters"))
    if [str(v.get_editor_property("parameter_name")) for v in vectors] != names[:len(vectors)]:
        raise RuntimeError("Unexpected PAL3 lighting collection layout")
    if len(vectors) < len(names):
        for name in names[len(vectors):]:
            v = unreal.CollectionVectorParameter()
            v.set_editor_property("parameter_name", name)
            v.set_editor_property("default_value", unreal.LinearColor(0, 0, 0, 0))
            vectors.append(v)
        params.set_editor_property("vector_parameters", vectors)
        if not unreal.EditorAssetLibrary.save_loaded_asset(params):
            raise RuntimeError("Cannot save PAL3 light collection")
    return params, names


def connect(source, output, target, pin):
    if not mel.connect_material_expressions(source, output, target, pin):
        raise RuntimeError(f"Cannot connect {source.get_name()} to {target.get_name()}.{pin}")


def custom(mat, x, y, description, sources, code):
    node = mel.create_material_expression(mat, unreal.MaterialExpressionCustom, x, y)
    node.set_editor_property("description", description)
    node.set_editor_property("output_type", unreal.CustomMaterialOutputType.CMOT_FLOAT3)
    inputs = []
    for name in sources:
        pin = unreal.CustomInput()
        pin.set_editor_property("input_name", name)
        inputs.append(pin)
    node.set_editor_property("inputs", inputs)
    node.set_editor_property("code", code)
    for name, (source, output) in sources.items():
        connect(source, output, node, name)
    return node


def vertex_lighting(mat, mode, collection, names):
    def node(cls, x, y):
        return mel.create_material_expression(mat, cls, x, y)

    args = {"Mode": (mode, ""),
            "WorldPos": (node(unreal.MaterialExpressionWorldPosition, -1550, -970), ""),
            "WorldN": (node(unreal.MaterialExpressionVertexNormalWS, -1550, -820), "")}
    args["CenterWS"] = (node(unreal.MaterialExpressionObjectPositionWS, -1550, -670), "")
    for i, key in enumerate(("Diffuse", "Ambient", "Emission")):
        param = node(unreal.MaterialExpressionVectorParameter, -1650, -510 + i * 185)
        param.set_editor_property("parameter_name", "Prop" + key)
        args["Prop" + key] = (param, "RGB")
    for i, name in enumerate(names):
        param = node(unreal.MaterialExpressionCollectionParameter, -1600, 880 + i * 115)
        param.set_editor_property("collection", collection)
        param.set_editor_property("parameter_name", name)
        args[name] = (param, "")
    # Distances in UE cm. Pos.w = outer radius (0 = infinite), Light.w = inner.
    # Use the nearest two sources at each vertex, then interpolate the clamped sum.
    def inputs(prefix):
        return ", ".join(f"{prefix}{i}" for i in range(MAX_LIGHTS))

    code = """
if (Mode < 1.5) return 1.0;
float4 positions[COUNT] = {POSITIONS};
float4 colors[COUNT] = {COLORS};
float3 N = WorldN * rsqrt(max(dot(WorldN, WorldN), 1e-8));
// CVD animated objects select by attenuated intensity at the object centre.
// Each light supplies both ambient and diffuse, regardless of the POL light radius.
if (Mode > 3.5) {
    float4 propPositions[COUNT] = {PROP_POS};
    float4 flags[COUNT] = {PROP_FLAGS};
    float2 scores = 0;
    int2 chosen = -1;
    [loop] for (int p=0; p<(int)Scene.x; ++p) {
        float d = distance(CenterWS, propPositions[p].xyz);
        float4 info = flags[p];
        float f = propPositions[p].w + d * (info.z + d * info.w);
        float score = dot(colors[p].rgb, float3(1,1,1)) * info.x / max(f, 1.0);
        if (score > scores.x) {
            scores = float2(score, scores.x);
            chosen = int2(p, chosen.x);
        } else if (score > scores.y) {
            scores.y = score;
            chosen.y = p;
        }
    }
    float3 base = 0.1 * PropAmbient + Scene.y * PropEmission;
    float3 result = 0;
    [unroll] for (int j=0; j<2; ++j) {
        int p = chosen[j];
        if (p < 0) continue;
        float3 delta = propPositions[p].xyz - WorldPos;
        float d = max(length(delta), 0.0001);
        float4 info = flags[p];
        float f = propPositions[p].w + d * (info.z + d * info.w);
        float diffuse = saturate(dot(N, delta / d)) * info.x / max(f, 0.01);
        result += base + colors[p].rgb * (info.y * PropAmbient + diffuse * PropDiffuse);
    }
    return saturate(chosen.x < 0 ? base : result);
}
float2 best = 1e30;
int2 ids = -1;
[loop] for (int i=0; i<(int)Scene.x; ++i) {
    float3 d = positions[i].xyz - WorldPos;
    float d2 = dot(d, d);
    if (d2 < best.x) {
        best = float2(d2, best.x);
        ids = int2(i, ids.x);
    } else if (d2 < best.y) {
        best.y = d2;
        ids.y = i;
    }
}
float3 lightSum = Mode < 2.5 ? 0.55 : 0.10;
[unroll] for (int k=0; k<2; ++k) {
    int index = ids[k];
    if (index < 0) continue;
    float4 source = positions[index];
    float4 radiance = colors[index];
    float dist = sqrt(max(best[k], 1e-8));
    float3 L = (source.xyz - WorldPos) / dist;
    float edge = max(radiance.w, source.w * 0.85);
    float att = source.w > 0 ? 1 - smoothstep(edge, max(edge + 0.001, source.w), dist) : 1;
    lightSum += radiance.rgb * saturate(dot(N, L)) * att;
}
return saturate(lightSum);
"""
    code = code.replace("COUNT", str(MAX_LIGHTS)).replace("POSITIONS", inputs("Pos")).replace("COLORS", inputs("Light"))
    code = code.replace("PROP_POS", inputs("PropPos")).replace("PROP_FLAGS", inputs("PropFlags"))
    vertex = custom(mat, -1100, 1000, "GameBox vertex lights", args, code)
    interp = node(unreal.MaterialExpressionVertexInterpolator, -620, 1000)
    connect(vertex, "", interp, "")
    return interp


def surface_lighting(mat, tex, tint, collection, names):
    def node(cls, x, y):
        return mel.create_material_expression(mat, cls, x, y)

    mode = node(unreal.MaterialExpressionScalarParameter, -1440, 580)
    mode.set_editor_property("parameter_name", "LightingMode")
    light = vertex_lighting(mat, mode, collection, names)
    uv = node(unreal.MaterialExpressionTextureCoordinate, -1250, 80)
    uv.set_editor_property("coordinate_index", 1)
    shadow = node(unreal.MaterialExpressionTextureSampleParameter2D, -950, 80)
    shadow.set_editor_property("parameter_name", "ShadowTex")
    connect(uv, "", shadow, "UVs")
    # OpenPAL3 multiplies UNORM samples. UE automatically decodes sRGB textures
    # and expects linear emissive. Keep the modulation in the original space.
    final = custom(mat, -340, -220, "GameBox diffuse and baked lighting", {
        "Albedo": (tex, "RGB"), "Baked": (shadow, "RGB"), "TintRGB": (tint, "RGB"),
        "Mode": (mode, ""), "Lighting": (light, "")
    }, """
if (Mode >= 0 && Mode < 0.5) return Albedo * TintRGB;
float3 encoded = lerp(12.92 * Albedo, 1.055 * pow(max(Albedo, 0.0), 1.0/2.4) - 0.055, step(0.0031308, Albedo));
// Fire sprites are added in display space in GameBox. Retain their low-intensity fringe.
if (Mode < 0) return encoded * TintRGB;
float3 lm = lerp(12.92 * Baked, 1.055 * pow(max(Baked, 0.0), 1.0/2.4) - 0.055, step(0.0031308, Baked));
float3 rgb = saturate(encoded * (Mode < 1.5 ? lm * (1.5 * 1.333) : Lighting));
return TintRGB * lerp(rgb / 12.92, pow((rgb + 0.055) / 1.055, 2.4), step(0.04045, rgb));
""")
    if not mel.connect_material_property(final, "", unreal.MaterialProperty.MP_EMISSIVE_COLOR):
        raise RuntimeError("Cannot connect PAL3 emissive")


def build(name, blend, collection, names):
    path = MAT_DIR + "/" + name
    if unreal.EditorAssetLibrary.does_asset_exist(path):
        mat = unreal.EditorAssetLibrary.load_asset(path)
        mel.delete_all_material_expressions(mat)
    else:
        mat = tools.create_asset(name, MAT_DIR, unreal.Material, None, unreal.MaterialFactoryNew())
    if mat is None:
        raise RuntimeError("create_asset failed: " + name)
    mat.set_editor_property("shading_model", unreal.MaterialShadingModel.MSM_UNLIT)
    mat.set_editor_property("blend_mode", blend)
    if blend != unreal.BlendMode.BLEND_OPAQUE:
        mat.set_editor_property("two_sided", True)

    def expr(cls, x, y):
        return mel.create_material_expression(mat, cls, x, y)

    tex = expr(unreal.MaterialExpressionTextureSampleParameter2D, -950, -350)
    tex.set_editor_property("parameter_name", "Pal3Tex")

    tint = expr(unreal.MaterialExpressionVectorParameter, -950, -550)
    tint.set_editor_property("parameter_name", "TintColor")
    tint.set_editor_property("default_value", unreal.LinearColor(1.0, 1.0, 1.0, 1.0))

    surface_lighting(mat, tex, tint, collection, names)

    if blend == unreal.BlendMode.BLEND_MASKED:
        mat.set_editor_property("opacity_mask_clip_value", 0.3)
        opacity = expr(unreal.MaterialExpressionMultiply, -250, 250)
        mel.connect_material_expressions(tex, "A", opacity, "A")
        mel.connect_material_expressions(tint, "A", opacity, "B")
        mel.connect_material_property(opacity, "", unreal.MaterialProperty.MP_OPACITY_MASK)
    elif blend != unreal.BlendMode.BLEND_OPAQUE:
        # Opacity = texture alpha * tint alpha
        opacity = expr(unreal.MaterialExpressionMultiply, -250, 250)
        mel.connect_material_expressions(tex, "A", opacity, "A")
        mel.connect_material_expressions(tint, "A", opacity, "B")
        if blend == unreal.BlendMode.BLEND_ADDITIVE:
            add_sprite_alpha_override(mat, tex, opacity)
        elif blend == unreal.BlendMode.BLEND_TRANSLUCENT:
            # shadow.tga is a display-space destination multiplier in R (24-bit)
            # or A (32-bit). UE has decoded RGB into linear space, but not alpha.
            # Black at opacity 1 - mask performs the multiply on a translucent quad.
            use_mask = expr(unreal.MaterialExpressionScalarParameter, -740, 650)
            use_mask.set_editor_property("parameter_name", "RoleShadow")
            opacity = custom(mat, -310, 590, "Role shadow mask", {
                "MaskMode": (use_mask, ""), "Grey": (tex, "R"), "AlphaMask": (tex, "A"),
                "BaseOpacity": (opacity, "")
            }, """
if (MaskMode < 0.5) return BaseOpacity;
float m = AlphaMask <= 0.04045 ? AlphaMask / 12.92 : pow((AlphaMask + 0.055) / 1.055, 2.4);
return 1 - (MaskMode > 1.5 ? m : Grey);
""")
            opacity.set_editor_property("output_type", unreal.CustomMaterialOutputType.CMOT_FLOAT1)
        mel.connect_material_property(opacity, "", unreal.MaterialProperty.MP_OPACITY)

    mel.recompile_material(mat)
    if not unreal.EditorAssetLibrary.save_asset(path):
        raise RuntimeError("save_asset failed: " + name)
    unreal.log("[Pal3Mat] created " + name)


if __name__ == "__main__":
    collection, names = lighting_collection()
    for suffix, blend in [("", unreal.BlendMode.BLEND_OPAQUE), ("_Masked", unreal.BlendMode.BLEND_MASKED),
                          ("_Alpha", unreal.BlendMode.BLEND_TRANSLUCENT), ("_Add", unreal.BlendMode.BLEND_ADDITIVE)]:
        build("M_Pal3Tex" + suffix, blend, collection, names)

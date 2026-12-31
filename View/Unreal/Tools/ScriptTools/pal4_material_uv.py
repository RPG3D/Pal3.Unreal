"""Wire the same UV0 scale and offset into PAL4 sky, background and water parents."""
import unreal


def connect_uv(material, diffuse):
    mel = unreal.MaterialEditingLibrary

    def node(kind, x, y, **properties):
        expression = mel.create_material_expression(material, kind, x, y)
        for key, value in properties.items():
            expression.set_editor_property(key, value)
        return expression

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

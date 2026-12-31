"""Generate the fixed EFT billboard vertex shader; existing assets are preserved."""
from pathlib import Path
import unreal

CODE = Path(__file__).with_name('shaders').joinpath('Pal4GpuBillboard.hlsl').read_text(encoding='utf-8')
mel = unreal.MaterialEditingLibrary

def create(name, blend):
    path = '/Game/PAL4/Materials/' + name
    mat=None
    if unreal.EditorAssetLibrary.does_asset_exist(path):
        mat=unreal.load_asset(path)
        owned=[e for e in mel.get_material_expressions(mat) if isinstance(e,unreal.MaterialExpressionCustom)
               and e.get_editor_property('description')=='PAL4 fixed billboard track (vertex stage)']
        if len(owned)!=1:raise RuntimeError('Unrecognized generated graph: '+path)
        old_names=[str(i.get_editor_property('input_name')) for i in owned[0].get_editor_property('inputs')]
        if 'Shape' not in old_names:
            mel.delete_all_material_expressions(mat)
        else:
            changed=owned[0].get_editor_property('code')!=CODE
            if changed:owned[0].set_editor_property('code',CODE)
            for e in mel.get_material_expressions(mat):
                if isinstance(e,(unreal.MaterialExpressionVectorParameter,unreal.MaterialExpressionScalarParameter)) and str(e.get_editor_property('parameter_name')) in ('Clock','Origin','GpuMode'):
                    if e.get_editor_property('use_custom_primitive_data'):
                        e.set_editor_property('use_custom_primitive_data',False);changed=True
            if changed:
                errors=mel.recompile_material(mat)
                if errors:raise RuntimeError(str(errors))
                if not unreal.EditorAssetLibrary.save_loaded_asset(mat):raise RuntimeError('Cannot save '+path)
            unreal.log('Updated '+path if changed else 'Keeping current '+path)
            return
    if mat is None:
        mat = unreal.AssetToolsHelpers.get_asset_tools().create_asset(
            name, '/Game/PAL4/Materials', unreal.Material, unreal.MaterialFactoryNew())
    if mat is None: raise RuntimeError('Cannot create ' + name)
    mat.set_editor_property('shading_model', unreal.MaterialShadingModel.MSM_UNLIT)
    mat.set_editor_property('blend_mode', blend)
    mat.set_editor_property('two_sided', True)
    mat.set_editor_property('float_precision_mode',unreal.MaterialFloatPrecisionMode.MFPM_FULL)
    def node(cls): return mel.create_material_expression(mat, cls)
    custom = node(unreal.MaterialExpressionCustom)
    custom.set_editor_property('description', 'PAL4 fixed billboard track (vertex stage)')
    custom.set_editor_property('code', CODE)
    custom.set_editor_property('output_type', unreal.CustomMaterialOutputType.CMOT_FLOAT3)
    tint_output=unreal.CustomOutput()
    tint_output.set_editor_property('output_name','Tint')
    tint_output.set_editor_property('output_type',unreal.CustomMaterialOutputType.CMOT_FLOAT4)
    custom.set_editor_property('additional_outputs', [tint_output])
    inputs = {}
    def vector(name):
        n=node(unreal.MaterialExpressionVectorParameter); n.set_editor_property('parameter_name',name)
        inputs[name]=(n,'RGBA'); return n
    vector('Clock'); vector('Origin')
    mode=node(unreal.MaterialExpressionScalarParameter)
    mode.set_editor_property('parameter_name','GpuMode')
    inputs['GpuMode']=(mode,'')
    for name in ['BaseScale','BaseColor','Info','Shape']:
        vector(name)
    for i in range(8):
        for prefix in ['Meta','Value','End','Start']: vector(prefix+str(i))
    for i in range(4):
        uv=node(unreal.MaterialExpressionTextureCoordinate);uv.set_editor_property('coordinate_index',i)
        inputs['UV'+str(i)]=(uv,'')
    inputs['WorldTime']=(node(unreal.MaterialExpressionTime),'')
    inputs['WorldPosition']=(node(unreal.MaterialExpressionWorldPosition),'')
    vertex=node(unreal.MaterialExpressionVertexColor)
    cpu_tint=node(unreal.MaterialExpressionAppendVector)
    if not mel.connect_material_expressions(vertex,'',cpu_tint,'A'):raise RuntimeError('CPU tint RGB')
    if not mel.connect_material_expressions(vertex,'A',cpu_tint,'B'):raise RuntimeError('CPU tint alpha')
    inputs['CpuTint']=(cpu_tint,'')
    custom_inputs=[]
    for name in inputs:
        item=unreal.CustomInput();item.set_editor_property('input_name',name);custom_inputs.append(item)
    custom.set_editor_property('inputs',custom_inputs)
    for name,(n,output) in inputs.items():
        if not mel.connect_material_expressions(n,output,custom,name): raise RuntimeError('Input '+name)
    tint=node(unreal.MaterialExpressionVertexInterpolator)
    if not mel.connect_material_expressions(custom,'Tint',tint,'VS'): raise RuntimeError('Tint interpolator')
    tex=node(unreal.MaterialExpressionTextureSampleParameter2D)
    tex.set_editor_property('parameter_name','Diffuse')
    tex.set_editor_property('texture',unreal.load_asset('/Engine/EngineResources/WhiteSquareTexture'))
    rgb=node(unreal.MaterialExpressionMultiply);alpha=node(unreal.MaterialExpressionMultiply)
    rgb_mask=node(unreal.MaterialExpressionComponentMask)
    for channel in ['r','g','b']:rgb_mask.set_editor_property(channel,True)
    rgb_mask.set_editor_property('a',False)
    mask=node(unreal.MaterialExpressionComponentMask)
    mask.set_editor_property('a',True)
    for channel in ['r','g','b']:mask.set_editor_property(channel,False)
    links=[mel.connect_material_expressions(tex,'RGB',rgb,'A'),
           mel.connect_material_expressions(tint,'',rgb_mask,'Input'),
           mel.connect_material_expressions(rgb_mask,'',rgb,'B'),
           mel.connect_material_expressions(tex,'A',alpha,'A'),
           mel.connect_material_expressions(tint,'',mask,'Input'),
           mel.connect_material_expressions(mask,'',alpha,'B'),
           mel.connect_material_property(rgb,'',unreal.MaterialProperty.MP_EMISSIVE_COLOR),
           mel.connect_material_property(alpha,'',unreal.MaterialProperty.MP_OPACITY),
           mel.connect_material_property(custom,'',unreal.MaterialProperty.MP_WORLD_POSITION_OFFSET)]
    if not all(links):raise RuntimeError('Cannot connect '+name)
    errors=mel.recompile_material(mat)
    if errors:raise RuntimeError(str(errors))
    if not unreal.EditorAssetLibrary.save_loaded_asset(mat):raise RuntimeError('Cannot save '+name)
    unreal.log('Created '+path)

create('M_Pal4Effect_GpuBillboard',unreal.BlendMode.BLEND_ADDITIVE)

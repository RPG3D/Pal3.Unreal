# JSON UMG 动画

`RuntimeWidgetLayout` 在 C++ 中解析和播放动画。旧布局可以继续只写 `root`。动画使用秒、控件 ID 和 UMG 属性名，不需要额外的动画资产。原生接口见 [JsonWidget.h](../Source/RuntimeWidgetLayout/Public/JsonWidget.h)。

## 示例

```json
{
  "root": {
    "type": "image",
    "id": "logo"
  },
  "animations": {
    "Enter": {
      "duration": 1.5,
      "tracks": [
        {"target":"logo","property":"Visibility","keys":[[0,"HitTestInvisible"]]},
        {"target":"logo","property":"RenderOpacity","keys":[[0,0],[0.4,1]]},
        {"target":"logo","property":"RenderTransform.Translation","ease":"OutCubic","keys":[[0,[0,-80]],[1,[0,0]]]},
        {"target":"logo","property":"RenderTransform.Scale","keys":[[0,[1.15,1.15]],[1.5,[1,1]]]},
        {"target":"logo","property":"Material.Threshold","keys":[[0,1],[1.5,0]]},
        {"target":"logo","property":"Material.Tint","keys":[[0,[1,0,0,1]],[1,[1,1,1,1]]]}
      ]
    }
  }
}
```

此例要求 UI 材质有标量 `Threshold` 和向量 `Tint`，普通图片可去掉两条材质轨道。

```csharp
var enter = new FName("Enter");
if (widget.SetElementMaterial("logo", material) && widget.PlayJsonAnimation(enter))
{
    widget.PauseJsonAnimation(enter);
    widget.SeekJsonAnimation(enter, 0.75f);
    widget.ResumeJsonAnimation(enter);
}
```

## 轨道规则

- 每帧为 `[时间, 值]`。时间严格递增，位于 0 到 `duration` 之间。首尾之外保持首尾值。同一动画不能重复绑定同一控件属性。无效目标、属性和关键帧导致布局构建失败，查日志 `[JsonAnim]`。
- 插值可选 `Linear`（默认）、`Step`、`InCubic`、`OutCubic`、`InOutCubic`、`InOutSine`。布尔、枚举始终使用阶梯插值。
- `RenderTransform.Translation`、`Scale`、`Shear` 使用二元数组，后两者也须写完整前缀。`RenderTransform.Angle` 用度数，`RenderTransformPivot` 用归一化二元数组。位移使用 Slate 逻辑单位。每帧按控件合并变换，保留其他通道。
- `RenderOpacity` 限于 0–1。`Visibility` 使用 `Visible`、`Hidden`、`Collapsed`、`HitTestInvisible`、`SelfHitTestInvisible`。透明度为 0 仍可能挡住输入。不要通过隐藏整个播放器所在的 UserWidget 实现延迟显示，隐藏后 Slate 可能停止 Tick。
- 颜色为线性 RGBA。Image 和 Text 用 `ColorAndOpacity`，Border 用 `BrushColor`，Button 背景用 `BackgroundColor`。普通路径只接受控件本身可读写且具有原生 getter、setter 的 Blueprint 属性，类型限 float、bool、字节枚举、FVector2D、FLinearColor，如进度条 `Percent`。不支持跨 UObject、数组下标及任意函数调用。
- `Material.参数名` 在播放或首次预览时绑定 Image / Border 的动态材质，数值对应标量，四元数组对应向量。参数不存在或类型不匹配时播放返回 false。用 `SetElementImage` 或 `SetElementMaterial` 换刷子会取消该控件的材质轨道，重新播放即可重新绑定。需要独立动画时不要在控件之间共享同一 MID。

## 播放与生命周期

- `PlayJsonAnimation(name, loop, playbackSpeed)` 从头播放，速度必须大于 0。JSON 的 `loop: true` 或调用参数任一为真则循环。后启动的动画接管同一控件的同名属性，其余轨道继续播放。
- `SeekJsonAnimation` 将秒数限制在时长内。在未启动时进入暂停预览。播放中跳转保留播放状态。`IsJsonAnimationPlaying` 只在推进时为真，`IsJsonAnimationActive` 包含暂停和预览。
- 正常播完或调用 `FinishJsonAnimation` 保留末帧并广播 `OnJsonAnimationFinished`。`StopJsonAnimation(name, restoreState)` 默认保留当前值，可恢复播放前的值，只影响仍归该动画所有的轨道。停止、被接管、重建与销毁不会发完成事件。
- 时钟来自 `URuntimeJsonWidget::NativeTick`。没有自建全局 Tick、MovieScene 依赖或手动 Root。权重混合、反播和任意嵌套属性暂未实现。

## 回归

UE 自动化用例 `SharpDemo.Widget.JsonAnimation` 覆盖解析、插值、属性接管、暂停、预览、倍速循环、状态恢复和控件重建。实际材质用法见 [Pal5ScreenEffect.cs](../Script/Pal5.Frontend/Pal5ScreenEffect.cs)。通过 RC 对实际 Widget 调用 `PauseJsonAnimation`、`SeekJsonAnimation`、`ResumeJsonAnimation`，参数为 `AnimationName` 和跳转时的 `Seconds`。

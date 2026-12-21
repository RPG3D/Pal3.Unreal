namespace Pal3.Runtime;

/// <summary>One staged PAL3 scene-load batch: localization key, fallback text and progress.</summary>
public readonly record struct Pal3SceneLoadStep(string TextKey, string Phase, float Progress);

/// <summary>
/// Shared PAL3 scene-loading stage schedule and progress bands, matching
/// Unreal's SceneManager/GameScene staged loader.
/// </summary>
public static class Pal3SceneLoadStages
{
    public const double LoadBudgetMs = 12.0;
    public const string PreparingTextKey = "loading.preparing";
    public const string PreparingPhase = "正在准备场景";
    public const string DonePhase = "完成场景";

    public static readonly Pal3SceneLoadStep Description =
        new("loading.description", "正在读取场景描述", .04f);
    public static readonly Pal3SceneLoadStep Unloading =
        new("loading.unloading", "正在卸载旧场景", .08f);
    public static readonly Pal3SceneLoadStep UnloadingComplete =
        new("loading.unloading", "正在卸载旧场景", .14f);
    public static readonly Pal3SceneLoadStep Model =
        new("loading.model", "正在读取场景模型", .20f);
    public static readonly Pal3SceneLoadStep Navigation =
        new("loading.navigation", "正在读取导航数据", .24f);
    public static readonly Pal3SceneLoadStep ActorData =
        new("loading.actor_data", "正在读取角色与物件数据", .28f);
    public static readonly Pal3SceneLoadStep Animation =
        new("loading.animation", "正在构建场景动画", .78f);
    public static readonly Pal3SceneLoadStep Arranging =
        new("loading.arranging", "正在布置场景", .80f);

    public static Pal3SceneLoadStep Textures(float fraction) =>
        new("loading.textures", "正在加载场景纹理", .28f + .22f * Clamp01(fraction));

    public static Pal3SceneLoadStep Mesh(float fraction) =>
        new("loading.mesh", "正在构建场景网格", .50f + .26f * Clamp01(fraction));

    public static Pal3SceneLoadStep Actors(int loaded, int total) =>
        new("loading.actors", "正在加载角色", .80f + .12f * loaded / System.Math.Max(1, total));

    public static Pal3SceneLoadStep Objects(int loaded, int total) =>
        new("loading.objects", "正在加载场景物件", .92f + .07f * loaded / System.Math.Max(1, total));

    private static float Clamp01(float value) => value < 0f ? 0f : value > 1f ? 1f : value;
}

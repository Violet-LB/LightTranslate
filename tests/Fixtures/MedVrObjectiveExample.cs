namespace LightTranslate.Tests.Fixtures;

// 合成调度目标。保留夹具类型名以复用原有窗口和复制断言。
internal static class MedVrObjectiveExample
{
    public const string Formula = @"\max \mathbb{E}_{s\sim\mathcal{S},\,a\sim p_\theta}\left\{U(s,a)-\lambda C(s,a)-\beta\left|d(s,a)-b(s)\right|-\gamma h(s,a)\right\}";
    public const string FormulaFromImage = @"\max_{\theta}\mathbb{E}_{s\sim\mathcal{S},\,\mathcal{T}\sim p_\theta}\left\{U(s,\mathcal{T})-\lambda C(s,\mathcal{T})-\beta\left|d(s,\mathcal{T})-b(s)\right|-\gamma h(s,\mathcal{T})\right\}\quad(7)";
    public const string Translation = "仓库调度练习。为货架状态 $s$ 选择一条合适的拣货路线。\n\n$$" +
        Formula + "$$\n\n用路线 $a$ 的收益 $U$、能耗 $C$ 和距离 $d$ 计算评分。比较目标距离 $b$，固定权重 $\\lambda$ 与 $\\beta$ 后，再计算不同路线的平均得分。";
}

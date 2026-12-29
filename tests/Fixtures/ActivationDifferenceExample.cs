namespace LightTranslate.Tests.Fixtures;

// 合成的传感器标定练习。测试断行、上下标、脚注和原图校对，所有数据均为虚构。
internal static class ActivationDifferenceExample
{
    public const string Source = "The calibration rack collects 10,000 voltage samples per trial. We compare two channels at port j. The faulty display reads δj = u_j - v_j and clips the midpoint to ⌊L 2⌋. Reconstruct the table and flag any uncertain indices.";
    public const string Broken = "标定架每次记录 10, 000 个读数。以 j 标记端口，通道 u_j 和 v_j 的差记作 δj。设记录长度为 L，中点为 ⌊L 2⌋，分别报告均值 u_j 和误差 e_j。";
    public const string Repaired = """
        标定架每次记录 10,000 个读数。以 $j$ 标记端口，通道 $u_j$ 和 $v_j$ 的差记作 $\delta_j$ [需核对：下标模糊]。设记录长度为 $L$，中点为 $\lfloor L/2\rfloor$，分别报告均值 $\bar{u}_j$ 和误差 $e_j$。
        """;

    public const string FromImage = """
        复核标定架的 10,000 个读数。端口 $j$ 有两条轨迹 $u_j$、$v_j$。比较 $\boldsymbol{\delta}_{\ell,0}$ 与 $\bar{\boldsymbol{\delta}}_j$。
        按序列长度 $L$ 找到 $\ell=\left\lfloor\frac{L}{2}\right\rfloor$〔注 2〕，将后半段的记录存入 $S^{\mathrm{run}}$。
        """;

    public const string TransformerFromImage = """
        合成练习采用两套仪器，对同一小车在长度为 $L$ 的轨道上行驶的路线做标定。扫描器起始时刻的输出记作 $\mathbf{h}^{\mathrm{base}}_{\ell,j}\in\mathbb{R}^{d}$，通过第二套标定后得到 $\mathbf{h}^{\mathrm{ft}}_{\ell,j}$。每个观测点都带有行号 $\ell$ 和采样编号 $j$，两者构成这次测量的完整索引。

        先保持车速不变，在轨道中段重复采样。用 $\Delta_{\ell,j}=\mathbf{h}^{\mathrm{ft}}_{\ell,j}-\mathbf{h}^{\mathrm{base}}_{\ell,j}$ 描述两条轨迹的差异。每次采样后都检查重复帧，保留采样时间以及校准前后的向量，避免把两次运行的结果混在同一轮比较中。

        最后按测量顺序记录 $\bar{\boldsymbol{\delta}}_j$，单独列出偏差超过阈值的端口。若同一端口两次测量的方向相反，则返回原始图像核对坐标轴的方向，检查编号是否在设备切换时被重置。
        """;
}

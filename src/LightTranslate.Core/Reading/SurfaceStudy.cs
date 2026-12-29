using LightTranslate.Core.Documents;

namespace LightTranslate.Core.Reading;

/// <summary>封面和研读样例共用这条解析函数。没有拟合数据，也不做概率归一化。</summary>
public static class SurfaceStudy
{
    public static double Value(double x, double y) =>
        Math.Exp(-((x + 1) * (x + 1) + y * y)) +
        .7 * Math.Exp(-((x - 1.2) * (x - 1.2) + (y + .8) * (y + .8)));

    public static ReadingSnapshot Example()
    {
        const string source = """
            # Reading a Two-Peak Surface

            ## 1  Two Gaussian components

            The cover shows the sum of two Gaussian functions. The horizontal axes are x and y. The height at each point is the value of the sum.

            $$ f(x,y)=e^{-((x+1)^2+y^2)}+0.7e^{-((x-1.2)^2+(y+0.8)^2)} $$

            The first component is centered at $(-1,0)$ and the second at $(1.2,-0.8)$. Each contributes to the height near the other, so the component centers need not be the maxima of the sum.

            ## 2  What does a cross section show?

            The orange line is the cross section at $y=0$. It passes through the center of the first component and misses the center of the second. Its lower right peak reflects both the weight and the position of the second component.

            $$ f(x,0)=e^{-(x+1)^2}+0.7e^{-(x-1.2)^2-0.64} $$

            ## 3  A limit on interpretation

            This surface is an analytic illustration. It has not been normalized to integrate to one, and its heights are not probabilities.
            """;
        string?[] translations =
        [
            "如何读懂双峰曲面",
            "1  两个高斯分量",
            "封面曲面由两个高斯函数相加得到。底面上的两个坐标轴分别为 x 和 y，曲面在每一点的高度等于两个函数值之和。",
            null,
            "第一个分量的中心为 $(-1,0)$，第二个分量的中心为 $(1.2,-0.8)$。由于两个分量在彼此的中心附近都有贡献，叠加后的峰值位置未必与分量中心重合。",
            "2  截面反映了什么？",
            "橙线为 $y=0$ 处的截线。它经过第一个分量的中心，但偏离了第二个分量的中心。因此，截线上右侧的峰较低，既与第二个分量的权重有关，也受其位置影响。",
            null,
            "3  解释边界",
            "该曲面用于演示解析函数。函数的积分未经归一化处理，曲面的高度也不能直接解释为概率。"
        ];
        var demo = ReadingSnapshot.FromText(source, "双峰曲面");
        var blocks = demo.Layout.Blocks.Select((block, i) =>
            translations[i] is { } translation
                ? block with { Translation = translation, Status = DocumentBlockStatus.Done }
                : block).ToArray();
        return demo with
        {
            IsExample = true,
            Layout = demo.Layout with { Blocks = blocks },
            CurrentBlockId = blocks[2].Id,
            Glossary = [new("Gaussian", "高斯"), new("cross section", "截面")]
        };
    }
}

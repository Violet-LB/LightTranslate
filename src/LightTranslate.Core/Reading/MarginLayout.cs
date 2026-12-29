namespace LightTranslate.Core.Reading;

public enum MarginSides { Auto, Both, Left, Right }

/// <summary>页边译注的目标上沿和高度以当前渲染尺寸计。布局后保持顺序，避免在密集页面上互相覆盖。</summary>
public readonly record struct MarginPlacement(double Desired, double Height);
public static class MarginLayout
{
    public static double[] Arrange(IReadOnlyList<MarginPlacement> cards, double pageHeight, int active, double gap=9)
    {
        var count = cards.Count;
        if (count == 0) return [];
        var top = new double[count];
        var extent = Math.Max(pageHeight, cards.Sum(c=>c.Height) + gap*(count-1));
        var pivot = Math.Clamp(active,0,count-1);
        var over = cards.Take(pivot).Sum(c=>c.Height+gap);
        var under = cards.Skip(pivot).Sum(c=>c.Height+gap)-gap;
        top[pivot] = Math.Clamp(cards[pivot].Desired,over,Math.Max(over,extent-under));
        for (var i=pivot-1;i>=0;i--)
        {
            over -= cards[i].Height+gap;
            top[i] = Math.Max(over,Math.Min(cards[i].Desired,top[i+1]-gap-cards[i].Height));
        }
        for (var i=pivot+1;i<count;i++)
        {
            under -= cards[i-1].Height+gap;
            top[i] = Math.Min(extent-under,Math.Max(cards[i].Desired,top[i-1]+cards[i-1].Height+gap));
        }
        return top;
    }
}

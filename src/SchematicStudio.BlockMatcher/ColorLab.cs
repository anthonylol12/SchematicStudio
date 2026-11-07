namespace SchematicStudio.BlockMatcher;

/// <summary>Color en espacio CIELAB (D65), pensado para medir diferencias como las percibe el ojo.</summary>
public readonly record struct ColorLab(double L, double A, double B)
{
    public static ColorLab FromRgb(byte r, byte g, byte b)
    {
        static double Lin(byte c)
        {
            double v = c / 255.0;
            return v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
        }
        double rl = Lin(r), gl = Lin(g), bl = Lin(b);
        double x = (rl * 0.4124 + gl * 0.3576 + bl * 0.1805) / 0.95047;
        double y = rl * 0.2126 + gl * 0.7152 + bl * 0.0722;
        double z = (rl * 0.0193 + gl * 0.1192 + bl * 0.9505) / 1.08883;
        static double F(double t) => t > 0.008856 ? Math.Cbrt(t) : 7.787 * t + 16.0 / 116;
        double fx = F(x), fy = F(y), fz = F(z);
        return new ColorLab(116 * fy - 16, 500 * (fx - fy), 200 * (fy - fz));
    }

    public double Chroma => Math.Sqrt(A * A + B * B);

    /// <summary>Diferencia de color CIEDE2000 (≈1 apenas perceptible, &gt;10 colores claramente distintos).</summary>
    public static double DeltaE2000(ColorLab c1, ColorLab c2)
    {
        const double kL = 1, kC = 1, kH = 1;
        double c1ab = c1.Chroma, c2ab = c2.Chroma;
        double cMean = (c1ab + c2ab) / 2;
        double g = 0.5 * (1 - Math.Sqrt(Math.Pow(cMean, 7) / (Math.Pow(cMean, 7) + Math.Pow(25, 7))));
        double a1 = (1 + g) * c1.A, a2 = (1 + g) * c2.A;
        double cp1 = Math.Sqrt(a1 * a1 + c1.B * c1.B), cp2 = Math.Sqrt(a2 * a2 + c2.B * c2.B);
        double hp1 = Hue(a1, c1.B), hp2 = Hue(a2, c2.B);

        double dL = c2.L - c1.L;
        double dC = cp2 - cp1;
        double dhp = cp1 * cp2 == 0 ? 0 : Math.Abs(hp2 - hp1) <= 180 ? hp2 - hp1 : hp2 - hp1 > 180 ? hp2 - hp1 - 360 : hp2 - hp1 + 360;
        double dH = 2 * Math.Sqrt(cp1 * cp2) * Math.Sin(Rad(dhp / 2));

        double lMean = (c1.L + c2.L) / 2;
        double cpMean = (cp1 + cp2) / 2;
        double hpMean = cp1 * cp2 == 0 ? hp1 + hp2
            : Math.Abs(hp1 - hp2) <= 180 ? (hp1 + hp2) / 2
            : hp1 + hp2 < 360 ? (hp1 + hp2 + 360) / 2 : (hp1 + hp2 - 360) / 2;

        double t = 1 - 0.17 * Math.Cos(Rad(hpMean - 30)) + 0.24 * Math.Cos(Rad(2 * hpMean))
                 + 0.32 * Math.Cos(Rad(3 * hpMean + 6)) - 0.20 * Math.Cos(Rad(4 * hpMean - 63));
        double dTheta = 30 * Math.Exp(-Math.Pow((hpMean - 275) / 25, 2));
        double rc = 2 * Math.Sqrt(Math.Pow(cpMean, 7) / (Math.Pow(cpMean, 7) + Math.Pow(25, 7)));
        double sl = 1 + 0.015 * Math.Pow(lMean - 50, 2) / Math.Sqrt(20 + Math.Pow(lMean - 50, 2));
        double sc = 1 + 0.045 * cpMean;
        double sh = 1 + 0.015 * cpMean * t;
        double rt = -Math.Sin(Rad(2 * dTheta)) * rc;

        double vl = dL / (kL * sl), vc = dC / (kC * sc), vh = dH / (kH * sh);
        return Math.Sqrt(vl * vl + vc * vc + vh * vh + rt * vc * vh);

        static double Hue(double a, double b)
        {
            if (a == 0 && b == 0) return 0;
            double h = Math.Atan2(b, a) * 180 / Math.PI;
            return h < 0 ? h + 360 : h;
        }
        static double Rad(double deg) => deg * Math.PI / 180;
    }
}

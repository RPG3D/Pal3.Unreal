using System.Runtime.InteropServices;

namespace Pal.UI.Frontend;

/// <summary>Transparent, straight-alpha RGBA in landscape coordinates. The paintings remain still.</summary>
public sealed class QuyuanEffects
{
    public const int Width = 768, Height = 432;
    private readonly byte[] _rgba = new byte[Width * Height * 4];
    private readonly bool _bottomUp;
    private readonly float[] _noise = new float[2048];

    public QuyuanEffects(bool bottomUp = false)
    {
        _bottomUp = bottomUp;
        var random = new Random(727);
        for (int i = 0; i < _noise.Length; i++) _noise[i] = (float)random.NextDouble();
    }

    private static float Frac(float v) => v - MathF.Floor(v);
    private int Row(int y) => (_bottomUp ? Height-1-y : y) * Width;
    private static uint Rgb(int r, int g, int b) => (uint)(r | g << 8 | b << 16);

    private void Dot(int x, int y, uint c, float alpha)
    {
        if ((uint)x >= Width || (uint)y >= Height || alpha < .004f) return;
        int p = (Row(y)+x)*4;
        int a = Math.Min(255, (int)(alpha*255));
        int old = (_rgba[p+3]*(255-a)+127)/255;
        int total = a + old;
        _rgba[p] = (byte)(((byte)c*a + _rgba[p]*old)/total);
        _rgba[p+1] = (byte)(((byte)(c>>8)*a + _rgba[p+1]*old)/total);
        _rgba[p+2] = (byte)(((byte)(c>>16)*a + _rgba[p+2]*old)/total);
        _rgba[p+3] = (byte)total;
    }

    // Squared radial falloff removes hard sprite edges at any viewport scale.
    private void Glow(float x, float y, float rx, float ry, uint c, float a)
    {
        if (a < .004f) return;
        float dx = 1 / rx, dy = 1 / ry;
        int x0 = Math.Max(0,(int)(x-rx)), x1 = Math.Min(Width-1,(int)(x+rx));
        int y0 = Math.Max(0,(int)(y-ry)), y1 = Math.Min(Height-1,(int)(y+ry));
        for (int j=y0; j<=y1; j++)
        {
            float v = (j-y)*dy;
            float h = 1 - v*v;
            for (int i=x0; i<=x1; i++)
            {
                float u = (i-x)*dx, w = h - u*u;
                if (w > 0) Dot(i,j,c,a*w*w);
            }
        }
    }

    public byte[] Draw(QuyuanSky sky)
    {
        float t = sky.Time, rain = sky.Wetness, clear = 1 - rain, day = 1 - sky.Night;
        var pixels = MemoryMarshal.Cast<byte,uint>(_rgba.AsSpan());
        uint haze = Rgb((int)(81+131*day), (int)(105+123*day), (int)(132+102*day));
        for (int y=0; y<Height; y++)
        {
            float distance = (y-199)/110f;
            float density = Math.Max(0,1-distance*distance);
            float fog = rain * (.035f + .25f*density*density);
            // Transparent texels carry a neutral RGB to keep bilinear filtering from darkening glints.
            pixels.Slice(Row(y), Width).Fill(haze | ((uint)(255*fog)<<24));
        }

        // The arc stays in the gap between the pavilion and the menu.
        float sunX = 452 + 15*MathF.Sin(t*.045f), sunY = 104 + 31*sky.Twilight;
        uint light = sky.Night > .6f ? 0xfffce7u : 0xc0edffu;
        Glow(sunX, sunY, 71, 71, light, clear*(.18f+.28f*sky.Twilight));
        float disc = clear*(.42f+.47f*sky.Night);
        if (disc>.01f)
        {
            for (int y=(int)sunY-16;y<=sunY+16;y++)
            for (int x=(int)sunX-16;x<=sunX+16;x++)
            {
                float d = MathF.Sqrt((x-sunX)*(x-sunX)+(y-sunY)*(y-sunY));
                Dot(x,y,light,disc*Math.Clamp(15.4f-d,0,1));
            }
        }
        for (int i=0; i<11; i++)
        {
            float x = Frac(_noise[i]+t*(.008f+.004f*_noise[21+i]))*1090-161;
            float y = 161+62*_noise[80+i]+4*MathF.Sin(t*.35f+i);
            Glow(x,y,146,13+25*_noise[60+i],haze,(.03f+.27f*rain)*(.5f+.5f*day));
        }
        Water(t,sunX,clear,sky.Night,light);
        Lanterns(t,sky.Night);
        Precipitation(t,rain*(1-sky.Snow), day);
        Flurries(t,sky.Current,(1-sky.Blend),rain,day);
        if (sky.Blend>0) Flurries(t,sky.Next,sky.Blend,rain,day);
        return _rgba;
    }

    private void Water(float t, float focus, float clear, float night, uint light)
    {
        // Perspective narrows the reflection toward the far bank. Each crest has
        // a distinct phase and speed and breaks up into much shorter highlights.
        for (int i=0; i<248; ++i)
        {
            float depth = _noise[i+100];
            float phase = t*(.28f+_noise[i+390]*.37f)+_noise[i+650]*10;
            float y = 221 + depth*81 + 1.65f*MathF.Sin(phase*2.8f);
            float lateral = 2*_noise[i+920]-1;
            float x = focus + lateral*(17+depth*66)+4*MathF.Sin(phase*3.4f+i);
            if (x<449 && y<247 || x<484 && y>281) continue;
            float w = MathF.Sin(phase*3.14159f);
            float opacity = w*w*(1-.84f*Math.Abs(lateral))*clear;
            float length = 1.3f + _noise[i+1200]*(4+depth*9);
            Glow(x,y+1.2f,length*1.3f,1.35f,0x604620,.28f*opacity);
            Glow(x,y,length,1.2f,light,.93f*opacity);
            if (i%11==0 && opacity>.46f)
            {
                float glint = (opacity-.46f)*1.8f;
                Glow(x,y,8,7,light,glint*.53f);
                Glow(x,y,1.3f,5,0xffffff,glint);
                Glow(x,y,6,1.5f,0xffffff,glint);
            }
        }
        for (int i=0;i<90;i++)
        {
            float x = 210+530*_noise[i+300], y=247+_noise[i+721]*111;
            if (!WaterAt(x,y)) continue;
            float v = .5f+.5f*MathF.Sin(t*2.2f+_noise[i]*40);
            Glow(x+3*v,y,4+12*_noise[i+830],1.3f,0xffffff,v*(.19f+.29f*clear)*(1-.6f*night));
        }
    }

    private static bool WaterAt(float x, float y) =>
        y >= 244 && y < 401 && x > 210 && (y<267 || x>365 && y < 278 || x > 465+(y-270)*.98f);

    private void Lanterns(float t, float night)
    {
        if (night < .01f) return;
        for (int i=0; i<3; i++)
        {
            float x = 208+27*i;
            float strength = (.87f+.055f*MathF.Sin(t*3.5f+i))*night;
            Glow(x,200,19,15,0x468bff,strength*.76f);
            Glow(x,196,3,5,0x77caff,strength);
            for (int k=0;k<7;k++)
                Glow(x+MathF.Sin(k*4+t*2)*2,244+3.2f*k,7,1.5f,0x55afff,
                    strength*(.18f+.13f*MathF.Sin(t*2.2f-k)));
        }
    }

    private void Precipitation(float t, float strength, float day)
    {
        if (strength<.01f) return;
        for (int i=0; i<470; i++)
        {
            float z = _noise[i+361], speed = 206+320*z, size = 4+z*10;
            float wind = .17f+.038f*MathF.Sin(.58f*t);
            float y = Frac(t*(speed/460)+_noise[i+954])*460-14;
            float x = Frac(_noise[i]+t*.008f)*910-40-wind*y;
            float alpha = (.13f+.23f*z)*strength;
            if (x>520 && y<340) alpha *= .45f;
            for (int j=0;j<size;j++)
            {
                float px=x-j*wind;
                int py=(int)y+j;
                float k=Frac(px), a=alpha*(j+1)/size;
                Dot((int)px,py,0xfffbee,a*(1-k));
                Dot((int)px+1,py,0xfffbee,a*k);
            }
        }
        // Projecting a circular capillary wave onto the low-angle lake gives
        // a thin ellipse. The highlight fades as its circumference expands.
        for (int i=0; i<138; i++)
        {
            float cycle = t*(.55f+.53f*_noise[i+290])+_noise[i+540];
            float age=Frac(cycle);
            int seed=(i*37+(int)cycle*73)%1536;
            float x=210+550*_noise[seed], y=244+146*_noise[seed+440];
            if (!WaterAt(x,y)) continue;
            float depth = .4f+(y-244)/155;
            float r = (1+16*age)*depth;
            float a = strength*(1-age)*(1-age);
            Glow(x,y-1,1.6f,3,0xfffbee,Math.Max(0,1-age*10)*strength);
            for (int j=-(int)r;j<=r;j++)
            {
                float h = MathF.Sqrt(Math.Max(0,r*r-j*j))*.18f;
                Dot((int)x+j,(int)(y-h),0x654622,a*day*.6f);
                Dot((int)x+j,(int)(y+h),0xffffff,a*.87f);
            }
        }
    }

    private void Flurries(float t, Season season, float amount, float wet, float day)
    {
        bool snow=season==Season.Winter, firefly=season==Season.Summer;
        if (!snow) amount *= 1-wet*.85f;
        if (firefly) amount *= 1-day;
        if (amount<.01f) return;
        int count = snow ? 184 : 29;
        for (int i=0;i<count;i++)
        {
            float z=_noise[i+1513];
            float phase=t*(.66f+z)+i*3.7f;
            if (firefly)
            {
                float x=55+420*_noise[i]+7*MathF.Sin(phase*.64f);
                float y=210+159*z+6*MathF.Cos(phase*.73f);
                float glow=amount*(.5f+.5f*MathF.Sin(phase));
                Glow(x,y,6,6,0x65f7ee,glow*.5f);
                Glow(x,y,1.6f,1.6f,0xbeffff,glow);
                continue;
            }
            float p=Frac(t*(snow?.06f:.082f)*(.67f+z)+_noise[2*i]);
            float leafX = Frac(_noise[i+617]+t*(.014f+.014f*z))*(snow?850:612)-40+MathF.Sin(phase)*12;
            float leafY = snow ? p*446-6 : 143+p*160+5*MathF.Cos(phase);
            float scale = (.74f+z*1.48f);
            float a = amount*Math.Min(1,Math.Min(p,1-p)*10);
            if(snow)
            {
                a*=Math.Clamp((wet*190+10-i)*.17f,0,1);
                Glow(leafX,leafY,scale,scale,0xffffff,a);
            }
            else
            {
                uint c=season==Season.Spring?0xb2b1faU:(i%2==0?0x2779daU:0x3257baU);
                a*=.52f+.48f*day;
                float dx=MathF.Cos(phase*2)*scale, dy=MathF.Sin(phase*2)*scale;
                Glow(leafX,leafY,scale*1.35f,scale,c,a);
                Glow(leafX+dx,leafY+dy,scale,scale*.82f,c,a);
            }
        }
    }
}

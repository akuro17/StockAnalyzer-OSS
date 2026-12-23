using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using SkiaSharp;
using StockAnalyzer.Core.Drawing;
using StockAnalyzer.Core.Drawing.Geometry;
using StockAnalyzer.Core.Models.Drawing;
using StockAnalyzer.Core.Models.Settings;

namespace StockAnalyzer.Core.Rendering;

/// <summary>Renders validated original controls in chart space; never writes projected points to storage.</summary>
public static class DrawingDeclarationRenderer
{
    public static AiChartDrawingPlacement Draw(int index,SKCanvas canvas,DrawingDeclaration d,
        IReadOnlyList<AiChartDrawingPoint> axis,AiChartPlotTransform transform,SKRect view,
        IReadOnlyList<CandleData>? candles,PriceScaleType scale,CancellationToken token=default,DrawingDeclarationPaint? userPaint=null,DrawingGroupWorld? group=null)
    {
        token.ThrowIfCancellationRequested();
        if (axis.Count!=d.Controls.Count) throw new ArgumentException("Missing declared control projection.");
        var projected=new AiChartPixelPoint[axis.Count];
        for(int i=0;i<axis.Count;i++)
        {
            var p=axis[i];
            if(group is {Domain:GroupCoordinateDomain.NormalizedScreenOverlay})
            {
                var (u,v)=group.Matrix.TransformPoint(p.BarIndex,(double)p.Price);
                projected[i]=new(view.Left+Math.Round(u*view.Width),view.Top+Math.Round(v*view.Height));
            }
            else
            {
                if(group is not null)
                {
                    if(!group.TryData(group.FullTimeMap,p.BarIndex+group.WindowStart,p.Price,out var x,out var price)) throw new ArgumentException("Group exceeds time axis.");
                    p=new(x-group.WindowStart,price);
                }
                projected[i]=d.CoordinateKind==DrawingCoordinateKind.ViewportNormalized
                    ? new(view.Left+Math.Round(p.BarIndex*view.Width),view.Top+Math.Round((double)p.Price*view.Height))
                    : new(transform.CenterXPx(p.BarIndex),transform.YPx(p.Price));
            }
        }
        if (d.Path is {} path)
        {
            if (path.Domain==VectorPathCoordinateDomain.DataTimePrice && (candles is null || candles.Count==0))
                throw new ArgumentException("Missing data-time projection for path.");
            var verdict=group is null?AiVectorPathRenderer.Render(canvas,path,view,candles,transform,scale,token):
                AiVectorPathRenderer.RenderProjected(canvas,path,view,candles,transform,scale,token,group);
            token.ThrowIfCancellationRequested();
            if (!verdict.IsValid) throw new ArgumentException(verdict.Errors[0].Message);
            return new(index,projected,true);
        }
        var stroke=userPaint is null ? SKColor.Parse(ChartSettingsConstants.DefaultDrawingColor) : new SKColor(userPaint.StrokeArgb);
        float width=(float)(userPaint?.StrokeWidthPx??1);
        if (!float.IsFinite(width) || width<0) throw new ArgumentException("Invalid saved declaration stroke width.");
        if (d.TextStyle is {} style)
        {
            var p=projected[0]; var report=DrawText(canvas,(float)p.XPx,(float)p.YPx,d.Text!,style,stroke,width,group);
            return new(index,projected,true,report);
        }
        using var paint=new SKPaint { Style=SKPaintStyle.Stroke,IsAntialias=true,Color=stroke,StrokeWidth=width,StrokeCap=SKStrokeCap.Round,StrokeJoin=SKStrokeJoin.Round };
        var settings=d.Smoothing;
        bool normalize=!settings.IsDefaultLegacy && settings.Domain==StrokeSimplificationDomain.NormalizedViewport && view.Width>1 && view.Height>1;
        double w=normalize?view.Width:1,h=normalize?view.Height:1;
        var screen=new SKPoint[projected.Length]; var n=0;
        for(int i=0;i<projected.Length;i++)
        {
            var p=new SKPoint((float)((projected[i].XPx-view.Left)/w),(float)((projected[i].YPx-view.Top)/h));
            if(n==0 || BezierSplineMath.DistanceSquared(screen[n-1],p)>=BezierSplineMath.EpsilonSquared) screen[n++]=p;
        }
        var simplified=new SKPoint[n]; var corners=new bool[n];
        int count=StrokeSimplifier.Simplify(screen.AsSpan(0,n),simplified,settings.SimplificationEpsilonPx/Math.Min(w,h),settings.CornerAngleThresholdDeg,corners);
        for(int i=0;i<count;i++) simplified[i]=new((float)(simplified[i].X*w+view.Left),(float)(simplified[i].Y*h+view.Top));
        if(count==1){paint.Style=SKPaintStyle.Fill;canvas.DrawCircle(simplified[0],paint.StrokeWidth/2,paint);}
        else if(count>1){using var shape=new SKPath();BezierSplineMath.BuildSmoothedPath(shape,simplified.AsSpan(0,count),corners.AsSpan(0,count),settings);canvas.DrawPath(shape,paint);}
        return new(index,projected,count>0);
    }

    private static FontResolutionReport DrawText(SKCanvas canvas,float x,float y,string text,TextStyleContract style,SKColor outline,float width,DrawingGroupWorld? group)
    {
        string? family=TextBlockLayoutEngine.NormalizeRequestedFamily(style.FontFamily);
        bool exact=family!=null && SKFontManager.Default.FontFamilies.Contains(family,StringComparer.OrdinalIgnoreCase);
        using var fallback=SKFontManager.Default.MatchCharacter('あ');
        string? target=exact?family:(fallback??SKTypeface.Default).FamilyName;
        using var fontStyle=new SKFontStyle(style.IsBold?SKFontStyleWeight.Bold:SKFontStyleWeight.Normal,SKFontStyleWidth.Normal,
            style.IsItalic?SKFontStyleSlant.Italic:SKFontStyleSlant.Upright);
        using var resolved=SKTypeface.FromFamilyName(target,fontStyle);
        var face=resolved??fallback??SKTypeface.Default;
        var report=TextBlockLayoutEngine.EvaluateFontResolution(style.FontFamily,face,exact,text);
        using var paint=new SKPaint { IsAntialias=true,Color=SKColors.Black,TextSize=style.FontSizePx,Typeface=face,
            FakeBoldText=style.IsBold&&!face.IsBold,TextSkewX=style.IsItalic&&!face.IsItalic?TextLayoutLimits.SyntheticItalicSkewX:0f };
        var block=TextBlockLayoutEngine.MeasureAndWrap(text,paint,style.LineSpacingFactor,style.MaxWidthPx,style.LetterSpacingPx);
        float hw=block.BlockWidthPx/2+style.BackgroundPaddingPx,hh=block.BlockHeightPx/2+style.BackgroundPaddingPx;
        var rect=new SKRect(-hw,-hh,hw,hh);
        using var bg=new SKPaint {Color=SKColors.White.WithAlpha(220),Style=SKPaintStyle.Fill};
        using var border=new SKPaint {Color=outline,StrokeWidth=width,Style=SKPaintStyle.Stroke,IsAntialias=true};
        canvas.Save();
        try
        {
            canvas.Translate(x,y);var angle=style.RotationDegrees+(group?.Angle??0);if(angle!=0)canvas.RotateDegrees(angle);
            if(group?.Reflected==true)canvas.Scale(1,-1);
            canvas.DrawRoundRect(rect,TextLayoutLimits.DefaultCornerRadiusPx,TextLayoutLimits.DefaultCornerRadiusPx,bg);
            canvas.DrawRoundRect(rect,TextLayoutLimits.DefaultCornerRadiusPx,TextLayoutLimits.DefaultCornerRadiusPx,border);
            TextBlockLayoutEngine.DrawLines(canvas,block.Lines,rect.Left+style.BackgroundPaddingPx,0,paint,style.Alignment,block.BlockWidthPx,style.LineSpacingFactor,style.LetterSpacingPx);
        }
        finally { canvas.Restore(); }
        return report;
    }
}

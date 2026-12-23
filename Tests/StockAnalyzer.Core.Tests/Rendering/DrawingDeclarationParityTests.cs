using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using SkiaSharp;
using StockAnalyzer.Core.Drawing;
using StockAnalyzer.Core.Drawing.Geometry;
using StockAnalyzer.Core.Models.Drawing;
using Xunit;
using Xunit.Abstractions;

namespace StockAnalyzer.Core.Tests.Rendering;

public sealed class DrawingDeclarationParityTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(65535,true)] [InlineData(65536,true)] [InlineData(65537,false)]
    public void GenericFlattenBudget_IsIndependentOfAiLimits(int vertices,bool allowed)
    {
        var commands=new List<VectorPathCommand>{VectorPathCommand.MoveTo(VectorPathPoint.Viewport(.1,.1))};
        for(int i=0;i<1023;i++) commands.Add(VectorPathCommand.ArcTo(.2,.1,0,false,true,VectorPathPoint.Viewport(i%2==0?.8:.2,.3)));
        for(int i=0;i<vertices-1-1023*64;i++) commands.Add(VectorPathCommand.LineTo(VectorPathPoint.Viewport(i%2==0?.6:.2,.2)));
        var result=VectorPathValidator.Validate(new(){Commands=commands});
        Assert.Equal(allowed,result.IsValid);
        if(allowed)Assert.Equal(vertices,result.EstimatedFlattenedVertices);
        else Assert.Contains(result.Errors,e=>e.Code==VectorPathValidator.ResourceLimitCode);
    }

    [Theory]
    [InlineData(4095,true)] [InlineData(4096,true)] [InlineData(4097,false)]
    public void GenericTextBudget_IsIndependentOfAi(int n,bool allowed)
    {
        DrawingDeclaration Make()=>DrawingDeclaration.CaptureText(DrawingStoredPoint.CreateIndex(1,1),new string('X',n),new());
        if(allowed){var d=Make(); Assert.Equal(n,d.Text!.Length);Assert.Throws<ArgumentOutOfRangeException>(()=>d.ValidateAi());}
        else Assert.Throws<JsonException>(()=>Make());
    }

    [Fact]
    public void ArcAffineCentripetalAndRdp_ExportActualLibraryValues()
    {
        var xy=new[]{new SKPoint(0,0),new SKPoint(2,3),new SKPoint(5,1),new SKPoint(9,4)};
        using var path=new SKPath();BezierSplineMath.BuildCentripetalCatmullRomSplinePath(path,xy,.25);
        using var uniform=new SKPath();BezierSplineMath.AppendUniformCatmullRomSplineRun(uniform,xy,.35);
        static double[][] Points(SKPath p)=>p.Points.Select(v=>new[]{(double)v.X,(double)v.Y}).ToArray();
        var retained=new SKPoint[4];int count=StrokeSimplifier.Simplify(xy,retained,2);
        var arc=VectorPathArcMath.NormalizeEndpointArc(1,2,8,7,2,1,30);
        var a=new VectorPathTransform(.5,-2,1.25,3,7,-4).Apply(2,3);
        var j=JsonSerializer.Serialize(new{cent=Points(path),uniform=Points(uniform),rdp=retained.Take(count).Select(p=>new[]{p.X,p.Y}),
            arc=new[]{arc.Rx,arc.Ry,arc.Lambda},affine=new[]{a.X,a.Y}});
        output.WriteLine("LIBRARY_VALUES="+j);
        Assert.Equal(10,path.PointCount);Assert.Equal(10,uniform.PointCount);Assert.InRange(count,2,4);
    }
}

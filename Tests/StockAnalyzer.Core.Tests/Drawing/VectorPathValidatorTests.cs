using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using SkiaSharp;
using StockAnalyzer.Core.Drawing;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Drawing;
using StockAnalyzer.Core.Rendering;
using Xunit;

namespace StockAnalyzer.Core.Tests.Drawing;

public sealed class VectorPathValidatorTests
{
    [Fact]
    public void ArcMath_ScalesRadiiWhenLambdaExceedsOne_AndHandlesDegeneracies()
    {
        VectorPathArcResolution coincident = VectorPathArcMath.NormalizeEndpointArc(10, 20, 10, 20, 5, 5, 0);
        Assert.Equal(VectorPathArcResolutionKind.NoOp, coincident.Kind);

        VectorPathArcResolution zeroRadius = VectorPathArcMath.NormalizeEndpointArc(0, 0, 100, 0, 0, 10, 0);
        Assert.Equal(VectorPathArcResolutionKind.LineTo, zeroRadius.Kind);

        VectorPathArcResolution scaled = VectorPathArcMath.NormalizeEndpointArc(0, 0, 100, 0, 10, 10, 0);
        Assert.Equal(VectorPathArcResolutionKind.Arc, scaled.Kind);
        Assert.Equal(25.0, scaled.Lambda, 6);
        Assert.Equal(50.0, scaled.Rx, 6);
        Assert.Equal(50.0, scaled.Ry, 6);
    }

    [Theory]
    [InlineData("<svg onload=alert(1)>")]
    [InlineData("http://example.com/icon.svg")]
    [InlineData("<script>fetch()</script>")]
    [InlineData("data:image/png;base64,AAAA")]
    public void Validate_RejectsRawSvgUrlsScriptsAndBitmaps(string payload)
    {
        var doc = new VectorPathDocument
        {
            Label = payload,
            Domain = VectorPathCoordinateDomain.NormalizedViewport,
            Commands = new[]
            {
                VectorPathCommand.MoveTo(VectorPathPoint.Viewport(0.1, 0.1)),
                VectorPathCommand.LineTo(VectorPathPoint.Viewport(0.9, 0.9))
            }
        };

        VectorPathValidationResult res = VectorPathValidator.Validate(doc);
        Assert.False(res.IsValid);
        Assert.Contains(res.Errors, e => e.Code == VectorPathValidator.UnsafeTokenCode);
    }

    [Fact]
    public void Validate_RejectsDomainMixing_NonFinite_AndNonLinearAxisTransform()
    {
        DateTime t0 = new(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var mixedDoc = new VectorPathDocument
        {
            Domain = VectorPathCoordinateDomain.NormalizedViewport,
            Commands = new[]
            {
                VectorPathCommand.MoveTo(VectorPathPoint.Viewport(0.1, 0.1)),
                VectorPathCommand.LineTo(VectorPathPoint.Data(t0, 100m))
            }
        };
        VectorPathValidationResult mixedRes = VectorPathValidator.Validate(mixedDoc);
        Assert.False(mixedRes.IsValid);
        Assert.Contains(mixedRes.Errors, e => e.Code == VectorPathValidator.DomainMismatchCode);

        var nanDoc = new VectorPathDocument
        {
            Domain = VectorPathCoordinateDomain.NormalizedViewport,
            Commands = new[]
            {
                VectorPathCommand.MoveTo(VectorPathPoint.Viewport(double.NaN, 0.5))
            }
        };
        Assert.Contains(VectorPathValidator.Validate(nanDoc).Errors, e => e.Code == VectorPathValidator.NonFiniteValueCode);

        var dataDocWithTransform = new VectorPathDocument
        {
            Domain = VectorPathCoordinateDomain.DataTimePrice,
            Transform = new VectorPathTransform(2.0, 0.0, 0.0, 1.0, 0.0, 0.0),
            Commands = new[]
            {
                VectorPathCommand.MoveTo(VectorPathPoint.Data(t0, 100m)),
                VectorPathCommand.LineTo(VectorPathPoint.Data(t0.AddDays(1), 105m))
            }
        };
        Assert.True(VectorPathValidator.Validate(dataDocWithTransform, PriceScaleType.Linear).IsValid);
        VectorPathValidationResult logRes = VectorPathValidator.Validate(dataDocWithTransform, PriceScaleType.Log);
        Assert.False(logRes.IsValid);
        Assert.Contains(logRes.Errors, e => e.Code == VectorPathValidator.NonLinearAxisMixingCode);

        var rotatedDataDoc = dataDocWithTransform with
        {
            Transform = new VectorPathTransform(1.0, 0.5, 0.0, 1.0, 0.0, 0.0)
        };
        Assert.Contains(
            VectorPathValidator.Validate(rotatedDataDoc, PriceScaleType.Linear).Errors,
            e => e.Code == VectorPathValidator.NonLinearAxisMixingCode);
    }

    [Fact]
    public void Validate_EnforcesCommandSubpathAndFlattenedVertexLimits()
    {
        var tooManyCommands = Enumerable.Range(0, VectorPathLimits.MaxCommands + 1)
            .Select(i => i == 0
                ? VectorPathCommand.MoveTo(VectorPathPoint.Viewport(0.1, 0.1))
                : VectorPathCommand.LineTo(VectorPathPoint.Viewport(0.2, 0.2)))
            .ToArray();
        VectorPathValidationResult cmdLimitRes = VectorPathValidator.Validate(new VectorPathDocument
        {
            Domain = VectorPathCoordinateDomain.NormalizedViewport,
            Commands = tooManyCommands
        });
        Assert.False(cmdLimitRes.IsValid);
        Assert.Contains(cmdLimitRes.Errors, e => e.Code == VectorPathValidator.ResourceLimitCode);

        var tooManySubpaths = Enumerable.Range(0, VectorPathLimits.MaxSubpaths + 1)
            .Select(_ => VectorPathCommand.MoveTo(VectorPathPoint.Viewport(0.5, 0.5)))
            .ToArray();
        Assert.Contains(
            VectorPathValidator.Validate(new VectorPathDocument
            {
                Domain = VectorPathCoordinateDomain.NormalizedViewport,
                Commands = tooManySubpaths
            }).Errors,
            e => e.Code == VectorPathValidator.ResourceLimitCode);

        var tooManyArcs = new List<VectorPathCommand> { VectorPathCommand.MoveTo(VectorPathPoint.Viewport(0.1, 0.1)) };
        int neededArcs = (VectorPathLimits.MaxFlattenedVertices / VectorPathLimits.EstimatedVerticesPerArc) + 1;
        for (int i = 0; i < neededArcs; i++)
        {
            tooManyArcs.Add(VectorPathCommand.ArcTo(0.2, 0.2, 0.0, false, true, VectorPathPoint.Viewport(0.9, 0.9)));
        }

        Assert.Contains(
            VectorPathValidator.Validate(new VectorPathDocument
            {
                Domain = VectorPathCoordinateDomain.NormalizedViewport,
                Commands = tooManyArcs
            }).Errors,
            e => e.Code == VectorPathValidator.ResourceLimitCode);
    }

    [Fact]
    public void AiVectorPathRenderer_EvenOddVsWinding_AndBoundsParity_WorkDeterministically()
    {
        static VectorPathCommand[] BuildConcentricSquares() => new[]
        {
            // Outer clockwise square [0.1, 0.9]^2
            VectorPathCommand.MoveTo(VectorPathPoint.Viewport(0.1, 0.1)),
            VectorPathCommand.LineTo(VectorPathPoint.Viewport(0.9, 0.1)),
            VectorPathCommand.LineTo(VectorPathPoint.Viewport(0.9, 0.9)),
            VectorPathCommand.LineTo(VectorPathPoint.Viewport(0.1, 0.9)),
            VectorPathCommand.Close(),
            // Inner clockwise square [0.3, 0.7]^2
            VectorPathCommand.MoveTo(VectorPathPoint.Viewport(0.3, 0.3)),
            VectorPathCommand.LineTo(VectorPathPoint.Viewport(0.7, 0.3)),
            VectorPathCommand.LineTo(VectorPathPoint.Viewport(0.7, 0.7)),
            VectorPathCommand.LineTo(VectorPathPoint.Viewport(0.3, 0.7)),
            VectorPathCommand.Close()
        };

        var viewport = new SKRect(0, 0, 100, 100);
        var styleBase = new VectorPathStyle
        {
            IsFilled = true,
            FillArgb = 0xFF00FF00,
            FillOpacity = 1.0,
            StrokeOpacity = 0.0
        };

        var evenOddDoc = new VectorPathDocument
        {
            Domain = VectorPathCoordinateDomain.NormalizedViewport,
            Commands = BuildConcentricSquares(),
            Style = styleBase with { FillRule = VectorPathFillRule.EvenOdd }
        };
        var windingDoc = evenOddDoc with
        {
            Style = styleBase with { FillRule = VectorPathFillRule.Winding }
        };

        using var evenOddBmp = new SKBitmap(100, 100);
        using (var canvas = new SKCanvas(evenOddBmp))
        {
            canvas.Clear(SKColors.Transparent);
            VectorPathValidationResult res = AiVectorPathRenderer.Render(canvas, evenOddDoc, viewport);
            Assert.True(res.IsValid);
        }

        using var windingBmp = new SKBitmap(100, 100);
        using (var canvas = new SKCanvas(windingBmp))
        {
            canvas.Clear(SKColors.Transparent);
            VectorPathValidationResult res = AiVectorPathRenderer.Render(canvas, windingDoc, viewport);
            Assert.True(res.IsValid);
        }

        Assert.Equal(0, evenOddBmp.GetPixel(50, 50).Alpha);
        Assert.Equal(255, windingBmp.GetPixel(50, 50).Alpha);
        Assert.True(AiVectorPathRenderer.TryComputeBounds(evenOddDoc, viewport, out SKRect bounds));
        Assert.InRange(bounds.Left, 9.5f, 10.5f);
        Assert.InRange(bounds.Right, 89.5f, 90.5f);
    }

    [Fact]
    public void AiVectorPathRenderer_InvalidOrCancelledStream_RendersNothing()
    {
        var viewport = new SKRect(0, 0, 64, 64);
        var invalidDoc = new VectorPathDocument
        {
            Domain = VectorPathCoordinateDomain.NormalizedViewport,
            Commands = new[]
            {
                VectorPathCommand.LineTo(VectorPathPoint.Viewport(0.9, 0.9))
            }
        };

        using var bmp = new SKBitmap(64, 64);
        using var canvas = new SKCanvas(bmp);
        canvas.Clear(SKColors.Transparent);

        VectorPathValidationResult res = AiVectorPathRenderer.Render(canvas, invalidDoc, viewport);
        Assert.False(res.IsValid);
        for (int y = 0; y < 64; y++)
        {
            for (int x = 0; x < 64; x++)
            {
                Assert.Equal(0, bmp.GetPixel(x, y).Alpha);
            }
        }

        var validDoc = new VectorPathDocument
        {
            Domain = VectorPathCoordinateDomain.NormalizedViewport,
            Commands = new[]
            {
                VectorPathCommand.MoveTo(VectorPathPoint.Viewport(0.1, 0.1)),
                VectorPathCommand.LineTo(VectorPathPoint.Viewport(0.9, 0.9))
            }
        };
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        AiVectorPathRenderer.Render(canvas, validDoc, viewport, cancellationToken: cts.Token);
        Assert.Equal(0, bmp.GetPixel(32, 32).Alpha);
    }
}

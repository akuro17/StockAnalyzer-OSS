using System;
using System.Collections.Generic;
using System.Linq;
using StockAnalyzer.Avalonia.Drawing.Serialization;
using StockAnalyzer.Core.Models.Drawing;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using StockAnalyzer.Avalonia.Drawing;
using StockAnalyzer.Avalonia.Tests.TestHelpers;
using StockAnalyzer.Avalonia.ViewModels;
using StockAnalyzer.Avalonia.Views.Chart;
using StockAnalyzer.Core.Models;
using Xunit;
using Point = Avalonia.Point;

namespace StockAnalyzer.Avalonia.Tests.Views.Chart;

[Collection("DrawingThemeContext State")]
public class FreehandChartInteractionTests
{
    [AvaloniaTheory]
    [InlineData("freehand")] [InlineData("text")] [InlineData("handle")]
    public void DeclaredMouse_MovesInPanelUnitsAndReadsBack(string gesture)
    {
        var candles=new List<CoreCandleData>();
        var start=new DateTime(2026,1,1,0,0,0,DateTimeKind.Utc);for(int i=0;i<40;i++)candles.Add(new(start.AddDays(i),100m,110m,90m,105m,1000));
        var vm=new ChartViewModel{Candles=candles,CurrentTool=DrawingTool.Pointer};vm.UpdateDrawingCoordinator();
        var chart=new ChartBaseControl{ViewModel=vm};var win=new Window{Width=800,Height=600,Content=chart};
        const decimal left=.25m,top=.25m,right=.75m,bottom=.75m;
        var a=DrawingStoredPoint.CreateViewportNormalized(left,top);var b=DrawingStoredPoint.CreateViewportNormalized(right,bottom);
        var dec=gesture=="text"?DrawingDeclaration.CaptureText(a,"move this text",new()):DrawingDeclaration.CaptureFreehand(new[]{a,b},Core.Drawing.StrokeSmoothingSettings.Default);
        IChartObject obj=gesture=="text"?new TextObject(default):new FreehandObject();
        DrawingDocumentCodec.RestoreDeclaration(obj,dec);
        try
        {
            win.Show();Assert.True(vm.ObjectManager.AddObject(obj));chart.InvalidateVisual();
            void Render(){AvaloniaHeadlessPlatform.ForceRenderTimerTick();Dispatcher.UIThread.RunJobs();}
            Render();Render();HeadlessWindowInput.WaitUntilHittable(win,new Point(100,120));
            var vp=obj is FreehandObject f?f.DeclarationViewport!:((TextObject)obj).DeclarationViewport!;
            var host=(ChartDataCoordinator)typeof(ChartBaseControl).GetField("_dataCoordinator",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!.GetValue(chart)!;
            var w=host.Transform.CanvasWidth;var h=host.Transform.CanvasHeight;
            Assert.True(w>1 && h>1,$"panel {w}x{h}");
            Point ToWindow(double x,double y)=>new(chart.ChartMarginLeft+Math.Round(x*w),chart.ChartMarginTop+Math.Round(y*h));
            var at=gesture switch {"text"=>ToWindow(.25,.25)+new Vector(10,0),"handle"=>ToWindow(.75,.75),_=>ToWindow(.5,.5)};
            if(gesture=="handle")vm.ObjectManager.SelectObject(obj.Id);
            win.MouseMove(at);win.MouseDown(at,MouseButton.Left);win.MouseMove(at+new Vector(32,16));Render();win.MouseUp(at+new Vector(32,16),MouseButton.Left);Render();
            var key=new DrawingDocumentKey("MSFT",TimeframeType.Daily);
            var doc=DrawingDocumentCodec.DeserializeFromJson(DrawingDocumentCodec.SerializeToJson(DrawingDocumentCodec.Capture(vm.ObjectManager,key,1)));
            var persisted=Assert.Single(doc.Contexts.SelectMany(c=>c.Objects)).Declaration!;
            decimal dx=32m/(decimal)w,dy=16m/(decimal)h;
            if(gesture=="handle")
            {
                Assert.Equal(a,persisted.Controls[0]);
                Assert.Equal(((decimal)Math.Round(.75*w)+32m)/(decimal)w,persisted.Controls[1].XValue);
                Assert.Equal(((decimal)Math.Round(.75*h)+16m)/(decimal)h,persisted.Controls[1].YValue);
            }
            else
            {
                Assert.Equal(left+dx,persisted.Controls[0].XValue);Assert.Equal(top+dy,persisted.Controls[0].YValue);
                if(gesture=="freehand"){Assert.Equal(right+dx,persisted.Controls[1].XValue);Assert.Equal(bottom+dy,persisted.Controls[1].YValue);}
            }
            using var mat=DrawingDocumentCodec.Materialize(doc);var after=Assert.Single(mat.Objects[ChartDrawingContextType.Standard]);Assert.IsType(obj.GetType(),after);
            Assert.True(after.HitTest(new Point(at.X-chart.ChartMarginLeft+32,at.Y-chart.ChartMarginTop+16),vp));
        }
        finally {win.Close();vm.Dispose();}
    }

    [AvaloniaFact]
    public void RealChart_RepeatedMouseStrokes_CommitEachGesture()
    {
        var previousMode = DrawingThemeContext.DrawingToolContinuationMode;
        var candles = new List<CoreCandleData>();
        var time = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        for (int i = 0; i < 40; i++)
            candles.Add(new CoreCandleData(time.AddDays(i), 100m, 110m, 90m, 105m, 1000));
        var vm = new ChartViewModel { Candles = candles, CurrentTool = DrawingTool.Freehand };
        vm.UpdateDrawingCoordinator();
        var chart = new ChartBaseControl { ViewModel = vm };
        var window = new Window { Width = 800, Height = 600, Content = chart };
        try
        {
            window.Show();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
            HeadlessWindowInput.WaitUntilHittable(window, new Point(100, 120));
            int expectedCount = 0;
            foreach (var mode in new[] { DrawingToolContinuationMode.ContinueDrawing, DrawingToolContinuationMode.ReturnToPointer })
            {
                DrawingThemeContext.SetDrawingToolContinuationModeForTesting(mode);
                for (int stroke = 0; stroke < 3; stroke++)
                {
                  Assert.Equal(DrawingTool.Freehand, vm.CurrentTool);
                  double x = 100 + stroke * 150;
                  window.MouseMove(new Point(x, 120));
                  window.MouseDown(new Point(x, 120), MouseButton.Left);
                  Assert.True(vm.DrawingEditCoordinator!.IsEditing,
                      $"Stroke {stroke + 1}: tool={vm.CurrentTool}, objects={vm.ObjectManager.Objects.Count}");
                  window.MouseMove(new Point(x + 20, 150));
                  AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                  window.MouseMove(new Point(x + 40, 130));
                  AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                  window.MouseUp(new Point(x + 60, 160), MouseButton.Left);
                  AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                  Assert.False(vm.DrawingEditCoordinator.IsEditing);
                  expectedCount++;
                  Assert.Equal(expectedCount, vm.ObjectManager.Objects.Count);
                  Assert.Equal(expectedCount, vm.DrawingEditCoordinator.UndoCount);
                  Assert.Equal(4, vm.ObjectManager.Objects[expectedCount - 1].Points.Count);
                  Assert.Equal(DrawingTool.Freehand, vm.CurrentTool);
              }
            }

            // --- Verification: Freehand Translation (Dragging stroke moves points and adds Move history) ---
            var targetObj = (FreehandObject)vm.ObjectManager.Objects[0];
            var initialPoints = new List<ChartPoint>(targetObj.Points);
            int undoCountBefore = vm.DrawingEditCoordinator!.UndoCount;

            vm.CurrentTool = DrawingTool.Pointer;

            window.MouseMove(new Point(120, 150));
            window.MouseDown(new Point(120, 150), MouseButton.Left);
            window.MouseMove(new Point(200, 250));
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            window.MouseUp(new Point(200, 250), MouseButton.Left);
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(initialPoints.Count, targetObj.Points.Count);
            Assert.Equal(undoCountBefore + 1, vm.DrawingEditCoordinator.UndoCount);

            // --- Verification: Shift-Click Deletion does not crash Skia and Undo restores safely ---
            int countBeforeDelete = vm.ObjectManager.Objects.Count;
            window.MouseMove(new Point(120, 150));
            window.MouseDown(new Point(120, 150), MouseButton.Left, RawInputModifiers.Shift);
            window.MouseUp(new Point(120, 150), MouseButton.Left, RawInputModifiers.Shift);
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(countBeforeDelete - 1, vm.ObjectManager.Objects.Count);

            // Force render passes: must NOT throw AccessViolationException or ObjectDisposedException
            chart.InvalidateVisual();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            // Undo deletion: object restored
            var undoRes = vm.DrawingEditCoordinator.Undo();
            Assert.True(undoRes.IsSuccess);
            Assert.Equal(countBeforeDelete, vm.ObjectManager.Objects.Count);

            // Force render pass on restored object: must render cleanly
            chart.InvalidateVisual();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
        }
        finally
        {
            window.MouseMove(new Point(-1, -1));
            window.Close();
            Dispatcher.UIThread.RunJobs();
            vm.DrawingEditCoordinator?.Dispose();
            DrawingThemeContext.SetDrawingToolContinuationModeForTesting(previousMode);
        }
    }
}

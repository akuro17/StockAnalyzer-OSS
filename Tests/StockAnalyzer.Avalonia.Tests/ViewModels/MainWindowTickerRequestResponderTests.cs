using CommunityToolkit.Mvvm.Messaging;
using StockAnalyzer.Avalonia.Common;
using StockAnalyzer.Avalonia.Tests.TestHelpers;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.ViewModels;

/// <summary>
/// <see cref="CurrentTickerRequestMessage"/> accepts exactly one reply. Every live <c>MainWindowViewModel</c> is a recipient on the
/// shared <see cref="WeakReferenceMessenger.Default"/> (an instance that is not disposed stays registered until it is collected),
/// so a second responder must leave the first answer in place instead of throwing into the sender.
/// </summary>
[Collection("MessengerSharedState")]
public class MainWindowTickerRequestResponderTests
{
    [Fact]
    public void Receive_WhenAnotherRecipientAlreadyReplied_KeepsTheFirstResponseAndDoesNotThrow()
    {
        var first = MainWindowViewModelFactory.Create();
        var second = MainWindowViewModelFactory.Create();
        try
        {
            var request = new CurrentTickerRequestMessage();
            first.Vm.Receive(request);
            string firstResponse = request.Response;

            var exception = Record.Exception(() => second.Vm.Receive(request));

            Assert.Null(exception);
            Assert.Equal(firstResponse, request.Response);
        }
        finally
        {
            first.Vm.Dispose();
            second.Vm.Dispose();
        }
    }

    [Fact]
    public void Send_WithTwoLiveMainWindowViewModels_DeliversOneResponseWithoutThrowing()
    {
        var first = MainWindowViewModelFactory.Create();
        var second = MainWindowViewModelFactory.Create();
        try
        {
            var request = new CurrentTickerRequestMessage();

            var exception = Record.Exception(() => WeakReferenceMessenger.Default.Send(request));

            Assert.Null(exception);
            Assert.True(request.HasReceivedResponse);
        }
        finally
        {
            first.Vm.Dispose();
            second.Vm.Dispose();
        }
    }

    [Fact]
    public void Send_PeriodAndTimeframeRequests_WithTwoLiveMainWindowViewModels_DeliverOneResponseWithoutThrowing()
    {
        // ChartViewModel.PerformInitialSync sends the ticker, the period and the timeframe request one after another.
        var first = MainWindowViewModelFactory.Create();
        var second = MainWindowViewModelFactory.Create();
        try
        {
            var period = new CurrentPeriodRequestMessage();
            var timeframe = new CurrentTimeframeRequestMessage();

            var periodException = Record.Exception(() => WeakReferenceMessenger.Default.Send(period));
            var timeframeException = Record.Exception(() => WeakReferenceMessenger.Default.Send(timeframe));

            Assert.Null(periodException);
            Assert.Null(timeframeException);
            Assert.True(period.HasReceivedResponse);
            Assert.True(timeframe.HasReceivedResponse);
        }
        finally
        {
            first.Vm.Dispose();
            second.Vm.Dispose();
        }
    }

    [Fact]
    public void Receive_PeriodAndTimeframe_WhenAnotherRecipientAlreadyReplied_KeepTheFirstResponse()
    {
        var first = MainWindowViewModelFactory.Create();
        var second = MainWindowViewModelFactory.Create();
        try
        {
            var period = new CurrentPeriodRequestMessage();
            var timeframe = new CurrentTimeframeRequestMessage();
            first.Vm.Receive(period);
            first.Vm.Receive(timeframe);
            int firstPeriod = period.Response;
            var firstTimeframe = timeframe.Response;

            var periodException = Record.Exception(() => second.Vm.Receive(period));
            var timeframeException = Record.Exception(() => second.Vm.Receive(timeframe));

            Assert.Null(periodException);
            Assert.Null(timeframeException);
            Assert.Equal(firstPeriod, period.Response);
            Assert.Equal(firstTimeframe, timeframe.Response);
        }
        finally
        {
            first.Vm.Dispose();
            second.Vm.Dispose();
        }
    }
}

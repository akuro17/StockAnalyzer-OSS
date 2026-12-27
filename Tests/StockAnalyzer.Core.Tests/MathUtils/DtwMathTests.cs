using System;
using System.IO;
using System.Diagnostics.Tracing;
using System.Linq;
using System.Threading;
using System.Text.RegularExpressions;
using StockAnalyzer.Core.MathUtils;
using Xunit;

namespace StockAnalyzer.Core.Tests.MathUtils
{
    public class DtwMathTests
    {
        private const int Precision = 10;

        [Fact]
        public void Calculate_IdenticalSeries_ReturnsZero()
        {
            double[] p = { 1, 2, 3, 4, 5 };
            Assert.Equal(0.0, DtwMath.Calculate(p, p), Precision);
        }

        [Fact]
        public void Calculate_SingleElementSeries_ReturnsAbsoluteDifference()
        {
            Assert.Equal(2.0, DtwMath.Calculate(new[] { 3.0 }, new[] { 5.0 }), Precision);
        }

        [Fact]
        public void Calculate_KnownSeries_MatchesHandDerivedAccumulatedCost()
        {
            // Accumulated squared cost D(4,4) = 2 (path 1-1, 3-2, 3-3, 4-3, 8-8), so DTW = sqrt(2).
            double[] p = { 1, 3, 4, 8 };
            double[] q = { 1, 2, 3, 8 };
            Assert.Equal(Math.Sqrt(2.0), DtwMath.Calculate(p, q), Precision);
        }

        [Fact]
        public void Calculate_IsSymmetric()
        {
            double[] p = { 1, 3, 4, 8, 2 };
            double[] q = { 1, 2, 3, 8 };
            Assert.Equal(DtwMath.Calculate(p, q), DtwMath.Calculate(q, p), Precision);
        }

        [Fact]
        public void Calculate_TimeShiftedSeries_IsSmallerThanEuclidean()
        {
            double[] p = { 0, 1, 2, 1, 0 };
            double[] q = { 1, 2, 1, 0, 0 };
            double euclidean = 0;
            for (int i = 0; i < p.Length; i++) euclidean += (p[i] - q[i]) * (p[i] - q[i]);

            Assert.True(DtwMath.Calculate(p, q) < Math.Sqrt(euclidean));
        }

        [Fact]
        public void Calculate_StretchedSeries_ReturnsZero()
        {
            double[] p = { 1, 2, 3 };
            double[] q = { 1, 1, 2, 2, 3, 3 };
            Assert.Equal(0.0, DtwMath.Calculate(p, q), Precision);
        }

        [Fact]
        public void Calculate_SingleElementAgainstSequence_SumsSquaredDifferences()
        {
            Assert.Equal(Math.Sqrt(2.0), DtwMath.Calculate(new[] { 2.0 }, new[] { 1.0, 3.0 }), Precision);
        }

        [Fact]
        public void Calculate_SakoeChibaBand_IsNotSmallerThanUnconstrained()
        {
            double[] p = { 0, 0, 0, 5, 0, 0, 0, 0 };
            double[] q = { 0, 5, 0, 0, 0, 0, 0, 0 };

            double free = DtwMath.Calculate(p, q);
            double banded = DtwMath.Calculate(p, q, sakoeChibaRadius: 1);

            Assert.True(banded >= free);
            Assert.False(double.IsInfinity(banded));
        }

        [Fact]
        public void Calculate_LargeRadius_EqualsUnconstrained()
        {
            double[] p = { 1, 3, 4, 8, 2, 7 };
            double[] q = { 1, 2, 3, 8, 6 };
            Assert.Equal(DtwMath.Calculate(p, q), DtwMath.Calculate(p, q, sakoeChibaRadius: 100), Precision);
        }

        [Fact]
        public void Calculate_LengthMismatchWithBand_ReturnsFiniteValue()
        {
            double[] p = { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10 };
            double[] q = { 1, 3, 5, 7, 10 };
            Assert.False(double.IsInfinity(DtwMath.Calculate(p, q, sakoeChibaRadius: 1)));
        }

        [Fact]
        public void Calculate_UnequalLengthsWithRadiusOne_MatchesHandDerivedBandedCost()
        {
            // Rows follow the longer series (6), columns the shorter (3); band centre = floor(i * 2 / 5) = 0,0,0,1,1,2.
            // Best in-band path 0-0, 1-0, 2-1, 3-1, 4-2, 5-2 costs 0 + 1 + 0 + 1 + 0 + 1 = 3.
            double[] p = { 0, 1, 2, 3, 4, 5 };
            double[] q = { 0, 2, 4 };

            Assert.Equal(Math.Sqrt(3.0), DtwMath.Calculate(p, q, sakoeChibaRadius: 1), Precision);
            Assert.Equal(Math.Sqrt(3.0), DtwMath.Calculate(q, p, sakoeChibaRadius: 1), Precision);
        }

        [Fact]
        public void Calculate_ExtremeLengthRatioWithRadiusOne_IsFiniteAndSymmetric()
        {
            double[] longSeries = new double[200];
            for (int i = 0; i < longSeries.Length; i++) longSeries[i] = i;
            double[] shortSeries = { 0, 100, 199 };

            double forward = DtwMath.Calculate(longSeries, shortSeries, sakoeChibaRadius: 1);
            double backward = DtwMath.Calculate(shortSeries, longSeries, sakoeChibaRadius: 1);

            Assert.False(double.IsInfinity(forward));
            Assert.False(double.IsNaN(forward));
            Assert.Equal(forward, backward, Precision);
        }

        [Fact]
        public void Calculate_ExplicitUnconstrainedRadius_EqualsDefault()
        {
            double[] p = { 1, 3, 4, 8, 2, 7 };
            double[] q = { 1, 2, 3, 8, 6 };
            Assert.Equal(DtwMath.Calculate(p, q), DtwMath.Calculate(p, q, DtwMath.UnconstrainedRadius), Precision);
        }

        [Fact]
        public void Calculate_RadiusZeroWithEqualLengths_EqualsEuclideanDistance()
        {
            double[] p = { 0, 0, 0, 5, 0, 0 };
            double[] q = { 0, 5, 0, 0, 0, 0 };
            double euclidean = 0;
            for (int i = 0; i < p.Length; i++) euclidean += (p[i] - q[i]) * (p[i] - q[i]);

            Assert.Equal(Math.Sqrt(euclidean), DtwMath.Calculate(p, q, sakoeChibaRadius: 0), Precision);
            Assert.True(DtwMath.Calculate(p, q) < Math.Sqrt(euclidean));
        }

        [Fact]
        public void Calculate_RadiusZeroWithUnequalLengths_IsFiniteAndSymmetric()
        {
            // Only the centre cells (columns 0,0,0,1,1,2) are allowed: 0-0, 1-0, 2-0, 3-1, 4-1, 5-2 costs 0 + 1 + 4 + 1 + 4 + 1 = 11.
            double[] p = { 0, 1, 2, 3, 4, 5 };
            double[] q = { 0, 2, 4 };

            Assert.Equal(Math.Sqrt(11.0), DtwMath.Calculate(p, q, sakoeChibaRadius: 0), Precision);
            Assert.Equal(Math.Sqrt(11.0), DtwMath.Calculate(q, p, sakoeChibaRadius: 0), Precision);
        }

        [Fact]
        public void Calculate_LongSeriesBeyondStackThreshold_MatchesIdentity()
        {
            double[] p = new double[600];
            for (int i = 0; i < p.Length; i++) p[i] = Math.Sin(i * 0.1);
            Assert.Equal(0.0, DtwMath.Calculate(p, p), Precision);
        }

        [Fact]
        public void Calculate_NaNInput_ReturnsNaN()
        {
            Assert.True(double.IsNaN(DtwMath.Calculate(new[] { 1.0, double.NaN, 3.0 }, new[] { 1.0, 2.0, 3.0 })));
        }

        [Fact]
        public void Calculate_EmptyInput_Throws()
        {
            Assert.Throws<ArgumentException>(() => DtwMath.Calculate(ReadOnlySpan<double>.Empty, new[] { 1.0 }));
        }

        [Fact]
        public void Calculate_NegativeRadius_Throws()
        {
            Assert.Throws<ArgumentException>(() => DtwMath.Calculate(new[] { 1.0 }, new[] { 1.0 }, DtwMath.UnconstrainedRadius - 1));
        }

        [Fact]
        public void PythonMirror_UnconstrainedRadiusMatchesCSharpConstant()
        {
            string script = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scripts", "server.py"));
            Match match = Regex.Match(script, @"^DTW_UNCONSTRAINED_RADIUS\s*=\s*(-?\d+)", RegexOptions.Multiline);

            Assert.True(match.Success);
            Assert.Equal(DtwMath.UnconstrainedRadius, int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture));
        }

        [Fact]
        public void Calculate_FlatSeries_ReturnsZero()
        {
            double[] p = { 5, 5, 5 };
            Assert.Equal(0.0, DtwMath.Calculate(p, p), Precision);
        }

        [Theory]
        [InlineData(1000, 1000)]
        [InlineData(1001, 1000)]
        [InlineData(1, 1000001)]
        public void BoundedDistancesEnforceLogicalProductIndependentOfBand(int n, int m)
        {
            double[] p = Enumerable.Range(0, n).Select(i => (double)(i % 13 - 6)).ToArray();
            double[] q = Enumerable.Range(0, m).Select(i => (double)(i % 17 - 9)).ToArray();
            var p2 = p.Select((v, i) => ((double)i, v)).ToArray();
            var q2 = q.Select((v, i) => ((double)i, v)).ToArray();
            var originalP = p.ToArray();
            var originalQ = q.ToArray();

            foreach (int radius in new[] { DtwMath.UnconstrainedRadius, 0, 1 })
            {
                double old = DtwMath.Calculate(p, q, radius);
                Assert.True(double.IsFinite(old));
                if ((long)n * m <= MathBufferLimits.DtwMaxMatrixCells)
                {
                    Assert.Equal(old, DtwMath.CalculateBounded(p, q, radius, default));
                    Assert.Equal(old, DtwMath.CalculateBounded(q, p, radius, default));
                }
                else
                {
                    Assert.Throws<ArgumentOutOfRangeException>(() => DtwMath.CalculateBounded(p, q, radius, default));
                    Assert.Throws<ArgumentOutOfRangeException>(() => DtwMath.CalculateBounded(q, p, radius, default));
                }
            }

            var old1 = FrechetMath.CalculateDiscreteFrechetDistance(p, q);
            var old2 = FrechetMath.CalculateDiscreteFrechetDistance2D(p2, q2);
            Assert.True(double.IsFinite(old1));
            Assert.True(double.IsFinite(old2));
            if ((long)n * m <= MathBufferLimits.DtwMaxMatrixCells)
            {
                Assert.Equal(old1, FrechetMath.CalculateDiscreteFrechetDistanceBounded(p, q, default));
                Assert.Equal(old1, FrechetMath.CalculateDiscreteFrechetDistanceBounded(q, p, default));
                Assert.Equal(old2, FrechetMath.CalculateDiscreteFrechetDistance2DBounded(p2, q2, default));
                Assert.Equal(old2, FrechetMath.CalculateDiscreteFrechetDistance2DBounded(q2, p2, default));
            }
            else
            {
                Assert.Throws<ArgumentOutOfRangeException>(() => FrechetMath.CalculateDiscreteFrechetDistanceBounded(p, q, default));
                Assert.Throws<ArgumentOutOfRangeException>(() => FrechetMath.CalculateDiscreteFrechetDistanceBounded(q, p, default));
                Assert.Throws<ArgumentOutOfRangeException>(() => FrechetMath.CalculateDiscreteFrechetDistance2DBounded(p2, q2, default));
                Assert.Throws<ArgumentOutOfRangeException>(() => FrechetMath.CalculateDiscreteFrechetDistance2DBounded(q2, p2, default));
            }
            Assert.Equal(originalP, p);
            Assert.Equal(originalQ, q);
        }

        [Fact]
        public void BoundedDistancesUseLongCellProductNotOverflowingInt()
        {
            var p = new double[50_000];
            var q = new double[50_000];
            var p2 = new (double, double)[50_000];
            var q2 = new (double, double)[50_000];
            Assert.Throws<ArgumentOutOfRangeException>(() => DtwMath.CalculateBounded(p, q, 0, default));
            Assert.Throws<ArgumentOutOfRangeException>(() => FrechetMath.CalculateDiscreteFrechetDistanceBounded(p, q, default));
            Assert.Throws<ArgumentOutOfRangeException>(() => FrechetMath.CalculateDiscreteFrechetDistance2DBounded(p2, q2, default));
        }

        [Fact]
        public void BoundedDistancesPreserveSpanValidationAndSingletons()
        {
            double[] one = { -3d }, two = { 5d };
            (double T, double P)[] a = { (-2d, -3d) }, b = { (1d, 1d) };
            Assert.Equal(8d, DtwMath.CalculateBounded(one, two, -1, default));
            Assert.Equal(8d, FrechetMath.CalculateDiscreteFrechetDistanceBounded(one, two, default));
            Assert.Equal(5d, FrechetMath.CalculateDiscreteFrechetDistance2DBounded(a, b, default));

            Assert.Throws<ArgumentException>(() => DtwMath.CalculateBounded(default, one, -1, default));
            Assert.Throws<ArgumentException>(() => DtwMath.CalculateBounded(one, default, -1, default));
            Assert.Throws<ArgumentException>(() => DtwMath.CalculateBounded(one, two, -2, default));
            Assert.Throws<ArgumentException>(() => FrechetMath.CalculateDiscreteFrechetDistanceBounded(default, one, default));
            Assert.Throws<ArgumentException>(() => FrechetMath.CalculateDiscreteFrechetDistanceBounded(one, default, default));
            Assert.Throws<ArgumentException>(() => FrechetMath.CalculateDiscreteFrechetDistance2DBounded(default, a, default));
            Assert.Throws<ArgumentException>(() => FrechetMath.CalculateDiscreteFrechetDistance2DBounded(a, default, default));

            double[] p = { -3, -1, 2, 4, -1, 5 }, q = { -3, 2, 5 };
            var p2 = p.Select((v, i) => (v, (double)(i - 6))).ToArray();
            var q2 = q.Select((v, i) => (v, (double)(i - 4))).ToArray();
            foreach (int r in new[] { -1, 0, 1, 3, int.MaxValue })
            {
                Assert.Equal(DtwMath.Calculate(p, q, r), DtwMath.CalculateBounded(p, q, r, default));
                Assert.Equal(DtwMath.Calculate(q, p, r), DtwMath.CalculateBounded(q, p, r, default));
            }
            Assert.Equal(FrechetMath.CalculateDiscreteFrechetDistance(p, q), FrechetMath.CalculateDiscreteFrechetDistanceBounded(p, q, default));
            Assert.Equal(FrechetMath.CalculateDiscreteFrechetDistance2D(p2, q2), FrechetMath.CalculateDiscreteFrechetDistance2DBounded(p2, q2, default));

            using var cts = new CancellationTokenSource();
            cts.Cancel();
            Assert.ThrowsAny<OperationCanceledException>(() => DtwMath.CalculateBounded(one, two, -1, cts.Token));
            Assert.ThrowsAny<OperationCanceledException>(() => FrechetMath.CalculateDiscreteFrechetDistanceBounded(one, two, cts.Token));
            Assert.ThrowsAny<OperationCanceledException>(() => FrechetMath.CalculateDiscreteFrechetDistance2DBounded(a, b, cts.Token));
        }

        [Theory]
        [InlineData(double.NaN)]
        [InlineData(double.PositiveInfinity)]
        [InlineData(double.NegativeInfinity)]
        public void BoundedDistancesTreatNonfiniteInputAsMissingNotZero(double invalid)
        {
            var p = new[] { -1d, invalid, 3d };
            var q = new[] { 2d, 0d };
            Assert.True(double.IsNaN(DtwMath.CalculateBounded(p, q, 0, default)));
            Assert.True(double.IsNaN(DtwMath.CalculateBounded(q, p, -1, default)));
            Assert.True(double.IsNaN(FrechetMath.CalculateDiscreteFrechetDistanceBounded(p, q, default)));
            Assert.True(double.IsNaN(FrechetMath.CalculateDiscreteFrechetDistanceBounded(q, p, default)));
            var q2 = new[] { (1d, -2d), (3d, 4d) };
            foreach (var p2 in new[] { new[] { (invalid, 1d) }, new[] { (1d, invalid) }, new[] { (-1d, 2d), (invalid, invalid) } })
            {
                Assert.True(double.IsNaN(FrechetMath.CalculateDiscreteFrechetDistance2DBounded(p2, q2, default)));
                Assert.True(double.IsNaN(FrechetMath.CalculateDiscreteFrechetDistance2DBounded(q2, p2, default)));
            }
            if (double.IsNaN(invalid))
            {
                Assert.True(double.IsNaN(DtwMath.Calculate(p, q)));
                Assert.True(double.IsNaN(FrechetMath.CalculateDiscreteFrechetDistance(p, q)));
                Assert.True(double.IsNaN(FrechetMath.CalculateDiscreteFrechetDistance2D(new[] { (invalid, 1d) }, q2)));
            }
        }

        [Theory]
        [InlineData(0, 2048)]
        [InlineData(1, 1024)]
        [InlineData(2, 1024)]
        public void BoundedDistanceCancelsAtActualRentAndReturnsTheLease(int kind, int bucketLength)
        {
            var p = Enumerable.Range(0, 1000).Select(i => (double)(i % 29 - 15)).ToArray();
            var q = Enumerable.Range(0, 1000).Select(i => (double)(i % 31 - 16)).ToArray();
            var p2 = p.Select((v, i) => ((double)i, v)).ToArray();
            var q2 = q.Select((v, i) => ((double)i, v)).ToArray();
            using var cts = new CancellationTokenSource();
            double Invoke(CancellationToken token) => kind switch
            {
                0 => DtwMath.CalculateBounded(p, q, -1, token),
                1 => FrechetMath.CalculateDiscreteFrechetDistanceBounded(p, q, token),
                _ => FrechetMath.CalculateDiscreteFrechetDistance2DBounded(p2, q2, token)
            };
            // Warm the relevant pool and establish the result before observing the next actual Rent event.
            double expected = Invoke(default);
            using (var listener = new CancelOnRent(cts, bucketLength))
            {
                var ex = Assert.ThrowsAny<OperationCanceledException>(() => Invoke(cts.Token));
                Assert.Equal(cts.Token, ex.CancellationToken);
                Assert.Equal(1, listener.Rents);
                Assert.Equal(1, listener.Returns);
            }
            Assert.Equal(expected, Invoke(default));
        }

        private sealed class CancelOnRent : EventListener
        {
            private readonly CancellationTokenSource _source;
            private readonly int _thread;
            private readonly int _bucketLength;
            private int _bufferId;
            public int Rents { get; private set; }
            public int Returns { get; private set; }

            public CancelOnRent(CancellationTokenSource source, int bucketLength)
            {
                _source = source;
                _thread = Environment.CurrentManagedThreadId;
                _bucketLength = bucketLength;
            }

            protected override void OnEventSourceCreated(EventSource eventSource)
            {
                if (eventSource.Name == "System.Buffers.ArrayPoolEventSource") EnableEvents(eventSource, EventLevel.Verbose);
            }

            protected override void OnEventWritten(EventWrittenEventArgs e)
            {
                if (_source is null || Environment.CurrentManagedThreadId != _thread
                    || e.Payload is null || e.Payload.Count < 2 || e.Payload[1] is not int size || size != _bucketLength)
                    return;

                if (e.EventName == "BufferRented")
                {
                    Rents++;
                    if (Rents == 1)
                    {
                        _bufferId = (int)e.Payload[0]!;
                        _source.Cancel();
                    }
                }
                else if (e.EventName == "BufferReturned" && Rents != 0 && (int)e.Payload[0]! == _bufferId)
                {
                    Returns++;
                }
            }
        }

    }
}

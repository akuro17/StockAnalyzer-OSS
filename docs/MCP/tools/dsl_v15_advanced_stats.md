# Advanced statistics (DSL v15)

These 16 functions occupy slots 1120..1135 of [sa_evaluate_expressions](sa_evaluate_expressions.md). All signatures are fixed. An array is a one-dimensional decimal sequence; any matrix is flattened row-major. Coordinates and time indices start at 0; order-statistic ranks start at 1. Logs are natural and probabilities are fractions. Supplied observations are neither dropped nor imputed (except exact zero differences in the paired rank test). No implicit broadcasting, missing-value sentinel or runtime dependency on an external statistics package.

A fit describes the supplied sample, not a forecast for every earlier bar. For a historical decision at t, supply only data available by t. Only the smoother explicitly reports states revised using future observations.

## Limits, costs and failures

Default MCP: 512 elements per array, 4,096 aggregate arena elements, 10,000 execution units per expression. More restrictive active limits still apply. The v15 local cap stays 512 under expanded profiles. Legal sizes do not guarantee that the current budget covers a calculation. The arena is shared across a batch; the work budget starts anew for each expression. Scratch caps below are logical bytes, not process memory or a guaranteed successful request size.

The existing evaluator checks resolved fixed arity before evaluating arguments. At correct arity, arguments evaluate left to right before function-level type checks. Scalars and arrays are not interchangeable. Then integer dimensions/caps precede length consistency and remaining ranges. Wrong arity, wrong kind/range and inconsistent lengths report WRONG_ARGUMENT_COUNT, DOMAIN_ERROR and DIMENSION_MISMATCH respectively. A zero declared denominator gives DIVISION_BY_ZERO; rank loss gives SINGULAR_MATRIX. Symmetry accepts max paired discrepancy <=1e-10*(1+maxabs(matrix)), then mirrors the lower triangle. A PD pivot must be positive and greater than 1e-14*maxabs(matrix). Compact QR rejects abs(Rjj)<=1e-12*max(abs(diag(R))). No regularization.

Each charged phase reserves work first, with max(1,floor(raw/32)) units. Calls charge their scans, elementary operations and heavier transforms; current remaining work, iterations and exact recovery can change success. Refusal gives BUDGET_EXCEEDED, never a partial value. An arena refusal uses the same code but the message identifies the requested result length and arena limit. Exhaustion of an iteration cap without convergence gives CONVERGENCE_FAILURE. Cancellation propagates. Numeric non-finite intermediates and final out-of-range decimal projections are distinct from statistical singularities. No result array is published until all components succeed. Inputs remain unchanged.

## 1120. mat_logdet(a, n)

A is a row-major n-by-n symmetric positive-definite matrix, n=1..16. Verify symmetry before reflecting the lower triangle. Unpivoted Cholesky L gives 2*sum(log(Lii)). A zero or sub-cutoff pivot is a domain error, not a regularized answer. Natural log determinant; [1] gives zero. O(n^3), 2,048 scratch bytes.

Example: `mat_logdet([4, 0, 0, 9], 2)`.

## 1121. mat_geig_sym_vecs(a, b, n)

A and B are symmetric n-by-n, n=1..16; B must be positive definite. Cholesky B=L*L', solve C=L^-1 A L^-T, symmetrize the derived C, then apply cyclic Jacobi. Stop initially or after a sweep when the maximum off-diagonal magnitude is <=1e-12*(1+maxabs(C)); at most 100 sweeps. Solve L'V=U. Columns are B-orthonormal, sorted by ascending eigenvalue (exact ties stable), with first largest-magnitude entry nonnegative. Flatten V by rows, not by columns. Repeated eigenvalues describe subspaces. O(n^3) per sweep, 12,544 scratch bytes.

Example: `mat_geig_sym_vecs([1, 0, 0, 1], [1, 0, 0, 1], 2)`.

## 1122. stat_log_sum_exp(values)

For 1..512 values, return the original decimal for a singleton, normalizing signed zero. Otherwise use m=max(x) and return m+log(sum(exp(x-m))). No weights or extra normalization. O(n), no kernel scratch.

Example: `stat_log_sum_exp([1000, 1000])`.

## 1123. stat_newey_west_se(x, maxLag)

T=2..512. Integer L=-1..T-1; -1 selects min(T-1,floor(4*(T/100)^(2/9))). Use centered autocovariances gamma(l) with divisor T, not T-l. Omega=gamma(0)+2*sum((1-l/(L+1))*gamma(l)), l=1..L. Return sqrt(Omega/T) in input units, zero for a constant. Clamp a negative Omega only when it is >=-1e-12*gamma(0); reject more negative values. O(T*(L+1)), 4,096 scratch bytes.

Example: `stat_newey_west_se([1, 3], 0)`.

## 1124. stat_arch_lm(resid, lags)

T<=512, integer q=1..16, m=T-q>q+1. Regress squared residuals at t=q..T-1 on an intercept and q lagged squares. Response SST<=1e-30 gives division by zero before rank testing. With R2=1-SSE/SST, clamp only excursions within 1e-12 of [0,1], reject larger ones. Return [m*R2,q,p,log_p] with asymptotic chi-square upper tail, q df. QR O(m*(q+1)^2) and separately charged gamma tail. Design can span two slabs; 76,800 logical scratch bytes.

Example: `stat_arch_lm([1, 2, 3, 4], 1)`.

## 1125. stat_shapiro_wilk(x)

For 3..512 observations, sort a copy and use the complete-sample AS R94 Shapiro-Wilk statistic. Centered SS<=1e-30 gives division by zero. Return [W,z,p,log_p]; z is oriented so the p-value is the normal upper tail. At n=3, W=(max-min)^2/(2*SS), p=6/pi*(asin(sqrt(W))-pi/3), z=-PhiInv(p). stat_shapiro_wilk([1,2,3]) gives DomainError: W=p=1 implies infinite z (negative infinity). A pair of tied observations at the n=3 lower endpoint also has no finite z. Reject W outside (0,1), invalid transforms and endpoint probabilities; do not clip or emit a sentinel. For n=4..11 use the small-sample gamma transform, otherwise log(1-W) with the large-sample coefficients. Sorting O(n log n), weight estimation, transforms and log-tail iterations; 8,192 scratch bytes.

Example: `stat_shapiro_wilk([1, 2, 4])`.

## 1126. stat_wilcoxon_signed(x, y)

Equal lengths 1..512. Drop only exact zero paired decimal differences; all zero gives a domain error. Compare signs before converting derived magnitudes. Assign one-based midranks, W=min(W+,W-), mu=m*(m+1)/4, v=m*(m+1)*(2m+1)/24-sum(t^3-t)/48 for tie sizes t. z=max(0,abs(W-mu)-0.5)/sqrt(v). Return [W,z,p,log_p]. No ties and m<=20: two-sided exact subset-sum tail; otherwise use the continuity-corrected two-sided normal approximation. O(m log m) ordering and a bounded 211-cell dynamic program for exact tails; 16,384 scratch bytes.

Example: `stat_wilcoxon_signed([1], [0])`.

## 1127. stat_dsr(returns, numTrials, srVar)

4..512 returns, positive integer numTrials N, srVar V>=0. Per-bar SR=mean/sampleSD. Let g=sample skew, k=sample excess kurtosis, D=1-g*SR+(k+2)*SR^2/4. SD<=1e-12 gives division by zero; D<=1e-12 gives a domain error. Benchmark SRstar=0 for N=1 or V=0; otherwise use sqrt(V)*((1-c)*(-PhiInv(1/N))+c*(-PhiInv(1/(N*e)))), c=Euler's constant. With z=(SR-SRstar)*sqrt(n-1)/sqrt(D), return [Phi(z),SRstar,SR,logSF(z)]. The last field is the log complement, not log of the first. First field matches stat_psr(returns,0) when N=1. O(n) moments plus quantiles and direct tail evaluation; no kernel scratch.

Example: `stat_dsr([-1, 1, 2, 0], 1, 0)`.

## 1128. ts_var_coef(panel, rows, cols, lag)

Rows T, columns K=2..4, integer lag p=1..4. Require T*K=len(panel)<=512, d=1+K*p<=16, m=T-p>d. Input rows follow time order; columns are series, never aligned implicitly. Regress current observations on [1,Y(t-1),...,Y(t-p)] by compact unpivoted QR. Return K*d coefficients by equation, intercept then lag-major component order. Intercept is in response units, slopes in response/predictor units. A coefficient-only fit does not require residual covariance to be PD. O(m*d*(d+K)); 24,576 scratch bytes.

Example: `ts_var_coef([0,0,1,0,0,1,1,1,2,0,1,3], 6, 2, 1)`.

## 1129. ts_var_ic(panel, rows, cols, lag)

Same design, sample and rank gate as ts_var_coef. With E residuals, Sigma=E'E/m, ll=-m*(K*(log(2*pi)+1)+logdet(Sigma))/2, k=K*d. Return [AIC,BIC,HQIC,ll], respectively adding 2*k, k*log(m), 2*k*log(log(m)) to -2*ll. Total log units; exclude covariance parameters. No direct equivalence to per-observation IC. After the original design QR, check exact design rank, residual rank/degrees of freedom and each positive pivot against 1e-14*maxabs(Sigma). Equality fails. Rounded noise cannot make a singular covariance PD; small positive residuals are not silently zeroed. Certify uncertain residuals/derived statistics from original decimals and recover logdet without first narrowing a tiny determinant. Costs include design QR, covariance, Cholesky and, when necessary, bounded exact certification; 26,624 scratch bytes.

Example: `ts_var_ic([0,0,1,0,0,1,1,1,2,0,1,3], 6, 2, 1)`.

## 1130. ts_eg_coint(y, x, maxLag)

Equal ordered series T<=512, integer L=0..8, m=T-1-L>L+2. Fit y=alpha+beta*x+u, no trend. Flat x or exactly flat first-stage residual gives division by zero. Otherwise the original design QR must pass. For p=0..L regress delta u[t] on u[t-1] and p lagged differences without an intercept, always t=L+1..T-1. Reject the first deficient candidate (singular matrix) or exact zero SSE (division by zero); do not skip it. Minimize m*log(SSE/m)+(p+1)*log(m) on the common sample, exact ties to smaller p, without refit. Return [coefficient/SE,beta,alpha,cv5]; SE uses SSE/(m-p-1) and the first diagonal element of (X'X)^-1. cv5=-3.33613-6.1101/m-6.823/m^2 (MacKinnon N=2, intercept); reject the null of no cointegration when statistic<cv5. Exact decimal residual certification can distinguish series identical in binary64. Preserve the QR cutoff in candidate comparisons and distinguish an exact tie from rounding. Costs include first stage and each candidate QR, residuals, exact certification/selection if needed; 53,248 scratch bytes.

Example: `ts_eg_coint([1,0,4,1,7,2,3,9], [0,1,2,3,4,5,6,7], 0)`.

## 1131. ssm_kalman_1d_smooth(series, q, r, initX, initP)

[non-causal] Offline local-level Rauch-Tung-Striebel smoothing uses later observations to revise earlier states. Do not use its historical points as live signals. T=1..512; variances q>=0,r>0,initP>0. At 0 the prior is a=initX,P=initP (no first q). K=P/(P+r), f=a+K*(y-a), V=(1-K)^2*P+K^2*r; next prediction f,V+q. Initialize the backward pass at the last filtered state and variance. G=V[t]/Ppred[t+1] when denominator>1e-30, otherwise zero. Correct state by G times next smoothed-minus-predicted state; correct variance analogously with G^2 and floor at zero. Return only smoothed states in input units. Two linear passes, 24,576 scratch bytes.

Example: `ssm_kalman_1d_smooth([0, 2], 0, 1, 0, 1)`.

## 1132. ssm_kf_loglik(y, m, f, h, q, r)

Scalar observations T=1..250, state dimension m=1..4. F,Q are m*m row-major, h has m entries, r>0. Q must be symmetric with minimum eigenvalue >=-1e-10*maxabs(Q), checked at unit scale for nonzero Q; no projection. Unlike the smoother the initial posterior is at -1: x=0,P=I, so F and Q apply before observation 0. Predict a=Fx,B=sym(FPF')+Q; v=y-h'a, S=h'Bh+r>0. Accumulate -(log(2*pi)+log(S)+v^2/S)/2. Update with K=Bh/S; Joseph covariance sym((I-Kh')B(I-Kh')'+rKK'). Returns total Gaussian log likelihood, not an optimizer. O(T*m^3) plus PSD certification, 1,024 scratch bytes.

Example: `ssm_kf_loglik([0], 1, [2], [1], [0], 1)`.

## 1133. rob_scale_qn(x)

For n=2..512, find the one-based h*(h-1)/2-th of |xi-xj| for i<j, h=floor(n/2)+1. Multiply by 2.21914*d. SaQnHybridCorrectionV1: n=2..12 uses .399356,.99365,.51321,.84401,.61220,.85877,.66993,.87344,.72014,.88906,.75743; n>12 uses n/(n+1.4) odd, n/(n+3.8) even, a deliberate departure from current robustbase defaults. Returns a scale in input units, zero for a constant. Weighted selection on sorted difference rows, O(n log n), no quadratic storage; 24,576 scratch bytes.

Example: `rob_scale_qn([0, 1])`.

## 1134. rob_scale_sn(x)

For n=2..512, take the floor(n/2)+1-th of n distances for each observation, including its own zero. Across these n inner values take the floor((n+1)/2)-th (one-based ranks). Multiply by 1.1926*c; n=2..9: .743,1.851,.954,1.351,.993,1.198,1.005,1.131; thereafter n/(n-.9) odd, 1 even. [0,1,10] has raw scale 1, not 10. Constant returns zero, units match input. Sorted row partition searches and outer ordering, O(n log n); 8,192 scratch bytes.

Example: `rob_scale_sn([0, 1, 10])`.

## 1135. rob_quantile_reg(y, x, rows, cols, tau)

Conditional quantile regression: n=rows, c=cols=1..15, p=c+1, n>p; len(y)=n, len(x)=n*c<=512. Regressors are row-major; 0<tau<1. Minimize sum(u*(tau-I(u<0))) with residual u=y-[1,x]*beta. Return [intercept,slopes...] in y and y/x units. Original-unit compact QR is the rank gate. After it passes, scale the response and each regressor by separate positive decimal powers; never rescale individual rows. Reduced Barrodale-Roberts signed dictionary, no alternative solver. Choose the smallest global variable ID with strictly negative reduced cost. Compare all positive candidate coefficients by exact step ratios, breaking exact ties by smallest basic ID; zero-length exchanges count. Check initial optimality and after each of at most 256 pivots. Feasibility, signs and ties are exact, not magnitude thresholds. No partial optimum, OLS start or walking an optimal face. Rescale optimal coefficients to original units, round the exact ratio to nearest-even binary64 and narrow once. Costs include original QR, setup, sign checks, each pivot, exact cell reconstruction when required, and final narrowing. Logical scratch <=24,576 bytes.

Example: `rob_quantile_reg([1, 3, 5], [0, 1, 2], 3, 1, 0.5)`.

## Reproducibility

Normal and chi-square right tails are computed directly in log space using regularized incomplete gamma series or continued fraction (at most 256 updates). Do not reconstruct log probabilities from rounded decimal p. For a positive z use log Q(1/2,z^2/2)-log(2) for the normal upper tail; the negative branch uses the stable log complement. The output may round a positive probability to zero without losing a finite log tail.

Small independent convention fixtures: the Shapiro n=3 endpoint above; Engle-Granger common m=100 gives cv5=-3.3979133; the smoother on [2] with q=3,r=1,initX=0,initP=1 returns [1], while the likelihood on [0] with F=[2],h=[1],Q=[0],r=1 is -log(10*pi)/2; Qn corrections at n=12,13,14 are .75743,13/14.4 and 14/17.8. Separate offline reference inputs and expected values are in the [five golden fixture files](../../../Tests/StockAnalyzer.Core.Tests/Calculator/Assets/DslV15Golden/). The local contracts, rather than package defaults, specify endpoints, denominator choices, exact comparisons and ordering.

Method references: [AS R94 implementation](https://github.com/wch/r-source/blob/trunk/src/library/stats/src/swilk.c), [MacKinnon 2010 Table 2](https://qed.econ.queensu.ca/pub/faculty/mackinnon/working-papers/qed_wp_1227.pdf), [robustbase scale definitions](https://github.com/cran/robustbase/blob/master/src/qn_sn.c) and [finite corrections](https://github.com/cran/robustbase/blob/master/R/qnsn.R).

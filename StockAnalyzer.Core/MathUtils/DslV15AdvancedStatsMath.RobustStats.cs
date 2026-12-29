using System;
using System.Numerics;
using System.Runtime.InteropServices;

namespace StockAnalyzer.Core.MathUtils;

internal static partial class DslV15AdvancedStatsMath
{
    internal static int RobustQnWorkForTest(int t)=>ScaleOrder.QnWeightedBound(t);
    private const int RobustPivotLimit = 256;
    private const long RobustMaxRaw = (long)DslExecutionBudget.CheapOperationsPerUnit * ((long)int.MaxValue + 1);
    private const int RobustMaxBytes = 24576;
    private const int RobustRowBits = 9;
    private const int RobustRowMask = (1 << RobustRowBits) - 1;

    internal static MathResult<decimal> RobScaleQn(scoped ReadOnlySpan<decimal> x, ref DslExecutionBudget budget)
        => RobustScale(x, true, ref budget);
    internal static MathResult<decimal> RobScaleSn(scoped ReadOnlySpan<decimal> x, ref DslExecutionBudget budget)
        => RobustScale(x, false, ref budget);

    internal static MathResult<decimal> RobustScale(scoped ReadOnlySpan<decimal> x, bool qn, ref DslExecutionBudget b,RobustAudit? audit=null)
    {
        b.ThrowIfCancellationRequested();
        int n = x.Length;
        if (n < 2 || n > DslArrayArena.MaxArrayLength) return MathResult<decimal>.Fail(MathErrorCode.DomainError);
        if (!BrPay("scale-inspect",8L*n+8,ref b,audit)) return MathResult<decimal>.Fail(MathErrorCode.BudgetExceeded);
        bool small = true, constant = true;
        for (int i=0;i<n;i++)
        {
            if ((i&63)==0) b.ThrowIfCancellationRequested();
            decimal v=x[i]; constant &= v==x[0];
            small &= v>=int.MinValue && v<=int.MaxValue && decimal.Truncate(v)==v;
        }
        if (constant) return MathResult<decimal>.Ok(0m);
        int count=(qn?4:2)*n;
        var rented=LargeBufferPool<int>.Rent(count);
        try
        {
            scoped ScaleOrder work=new ScaleOrder(x,rented.AsSpan(0,count),small,qn,audit);
            scoped DslExecutionBudget scopedBudget=b;
            try{return work.Run(qn,ref scopedBudget);}
            finally{b.RemainingOps=scopedBudget.RemainingOps;b.LastError=scopedBudget.LastError;}
        }
        finally { LargeBufferPool<int>.Return(rented,clearArray:false); }
    }

    private ref struct ScaleOrder
    {
        private readonly ReadOnlySpan<decimal> x;
        private readonly Span<int> idx,rows,left,right;
        private readonly bool small;
        private readonly RobustAudit? audit;
        private readonly int n;
        internal ScaleOrder(ReadOnlySpan<decimal> v,Span<int> pool,bool quick,bool qn,RobustAudit? obs)
        {
            x=v;n=v.Length;small=quick;audit=obs;idx=pool[..n];rows=pool.Slice(n,n);
            left=qn?pool.Slice(2*n,n):default;right=qn?pool.Slice(3*n,n):default;
        }
        private static int LogCeil(int v)=>v<=1?0:32-BitOperations.LeadingZeroCount((uint)(v-1));
        private static int Pair(int lo,int hi)=>(hi<<RobustRowBits)|lo;
        private int MidKey(int r)=>Pair(idx[r],idx[(left[r]+right[r])>>1]);
        private static DecimalMagnitude Gap(decimal lo,decimal hi,scoped Span<int> bits)
        {
            var h=DecimalMagnitude.FromDecimal(hi,bits);var l=DecimalMagnitude.FromDecimal(lo,bits);
            return lo>=0?h.Subtract(l):hi<=0?l.Subtract(h):h.Add(l);
        }
        private int Compare(int a,int c,int mode,ref DslExecutionBudget b)
        {
            if(mode==0)return x[a].CompareTo(x[c]);
            audit?.Poll("scale-gap");
            b.ThrowIfCancellationRequested();
            if (mode==2){a=MidKey(a);c=MidKey(c);}
            decimal l=x[a&RobustRowMask],h=x[a>>RobustRowBits],l2=x[c&RobustRowMask],h2=x[c>>RobustRowBits];
            if(small) return ((long)h-(long)l).CompareTo((long)h2-(long)l2);
            Span<int> bits=stackalloc int[4];
            return Gap(l,h,bits).CompareTo(Gap(l2,h2,bits));
        }
        private void Sift(Span<int> a,int i,int end,int mode,ref DslExecutionBudget b)
        {
            int v=a[i]; b.ThrowIfCancellationRequested();
            for(int child=2*i+1;child<end;child=2*i+1)
            {
                if(child+1<end&&Compare(a[child],a[child+1],mode,ref b)<0)child++;
                if(Compare(v,a[child],mode,ref b)>=0)break;
                a[i]=a[child];i=child;
            }
            a[i]=v;
        }
        private bool Sort(Span<int> a,int mode,ref DslExecutionBudget b)
        {
            int k=mode==0?4:small?12:256;
            if(!BrPay(mode==0?"input-sort":"inner-sort",3L*n*(LogCeil(n)+1)*(k+12)+12*n+16,ref b,audit))return false;
            if(mode==0)for(int i=0;i<n;i++)
            {if((i&63)==0)b.ThrowIfCancellationRequested();idx[i]=i;if(!left.IsEmpty){left[i]=i+1;right[i]=n-1;}}
            for(int i=a.Length/2-1;i>=0;i--)Sift(a,i,a.Length,mode,ref b);
            for(int h=a.Length-1;h>0;h--){(a[0],a[h])=(a[h],a[0]);Sift(a,0,h,mode,ref b);}
            return true;
        }
        private void Insertion(Span<int> a,ref DslExecutionBudget b)
        {
            for(int i=1;i<a.Length;i++)
            {
                int v=a[i],j=i;while(j>0&&Compare(a[j-1],v,2,ref b)>0){a[j]=a[j-1];j--;}a[j]=v;
            }
        }
        private void Divide(Span<int> a,int pivot,ref DslExecutionBudget b,out int low,out int high)
        {
            int i=0;low=0;high=a.Length;
            while(i<high)
            {
                int c=Compare(a[i],pivot,2,ref b);
                if(c<0){(a[i],a[low])=(a[low],a[i]);low++;i++;}
                else if(c>0){--high;(a[i],a[high])=(a[high],a[i]);}
                else i++;
            }
        }
        private int Select(Span<int> a,int pos,ref DslExecutionBudget b)
        {
            while(a.Length>32)
            {
                int ng=0;
                for(int i=0;i<a.Length;i+=5)
                {
                    var g=a.Slice(i,Math.Min(5,a.Length-i));Insertion(g,ref b);int mid=i+(g.Length-1)/2;
                    (a[mid],a[ng])=(a[ng],a[mid]);ng++;
                }
                int pivot=Select(a[..ng],(ng-1)/2,ref b);
                Divide(a,pivot,ref b,out int lo,out int hi);
                if(pos<lo)a=a[..lo];else if(pos>=hi){a=a[hi..];pos-=hi;}else return pivot;
            }
            Insertion(a,ref b);return a[pos];
        }
        private int Weighted(Span<int> a,int rank,ref DslExecutionBudget b)
        {
            while(true)
            {
                int v=Select(a,a.Length/2,ref b);Divide(a,v,ref b,out int l,out int h);
                int wl=0,we=0;for(int i=0;i<h;i++){if((i&63)==0)b.ThrowIfCancellationRequested();int j=a[i];int w=right[j]-left[j]+1;if(i<l)wl+=w;else we+=w;}
                if(rank<=wl)a=a[..l];else if(rank>wl+we){a=a[h..];rank-=wl+we;}else return MidKey(v);
            }
        }

        // Immutable bounds, not an input cache. B(t)=t(t-1)/2+2t+1 for t<=32;
        // else B(t)=10g+2t+B(g)+B(t-max(1,3*((g-1)/2-1))), g=ceil(t/5).
        // Entry W(t)=B(t)+2t+W(floor(t/2)); W(0)=0. Exact budget lookup is O(1)
        // before the next selection reservation, including for an exhausted caller.
        private static readonly ReadOnlyMemory<ushort> WeightedWork=new ushort[]
        {
            0,5,15,21,38,46,61,71,99,111,132,146,176,192,219,237,
            284,304,337,359,403,427,466,492,549,577,622,652,710,742,793,827,
            909,928,981,1015,1102,1138,1197,1218,1297,1273,1318,1353,1428,1484,1569,1608,
            1688,1725,1731,1750,1832,1810,1863,1900,2019,2077,2170,2211,2287,2257,2332,2357,
            2478,2458,2523,2562,2595,2620,2693,2667,2779,2818,2917,2977,3126,3169,3217,3189,
            3311,3336,3284,3327,3399,3440,3486,3534,3650,3632,3715,3748,3815,3842,3922,3898,
            4036,4077,4179,4241,4339,4229,4310,4402,4529,4558,4543,4588,4668,4642,4724,4751,
            4844,4889,4976,5019,5160,5210,5294,5278,5383,5418,5372,5401,5511,5495,5586,5629,
            5728,5788,5811,5758,5883,5926,6032,6096,6262,6154,6243,6337,6457,6368,6436,6483,
            6626,6635,6762,6791,6866,6913,7002,6980,7176,7205,7224,7271,7393,7438,7460,7512,
            7679,7621,7698,7743,7677,7708,7829,7815,7918,7955,7982,8013,8096,8082,8198,8243,
            8401,8463,8490,8439,8584,8629,8611,8673,8785,8854,8992,9127,9101,9167,9239,9118,
            9322,9418,9508,9421,9662,9711,9806,9817,10005,9900,9801,9891,10003,9981,10151,10182,
            10289,10338,10398,10373,10407,10438,10461,10510,10710,10757,10783,10837,10966,10941,11022,11069,
            11106,11160,11319,11307,11427,11507,11538,11529,11750,11738,11821,11860,11963,11996,12019,12007,
            12182,12181,12204,12274,12275,12319,12398,12445,12506,12570,12601,12529,12684,12731,12725,12789,
            12980,13051,13224,13361,13280,13245,13329,13225,13418,13516,13471,13539,13743,13794,13773,13864,
            14081,13996,14029,14080,14273,14286,14472,14369,14502,14670,14478,14491,14651,14684,14780,14860,
            15036,15018,15078,15106,15215,15266,15328,15305,15464,15497,15524,15575,15786,15603,15632,15754,
            15999,16053,16187,16236,16232,16288,16384,16324,16502,16551,16542,16598,16783,16773,16860,16942,
            17099,17027,17051,17041,17111,17193,17282,17317,17292,17313,17379,17382,17524,17559,17586,17576,
            17739,17740,17767,17839,17915,17839,17942,17991,18120,18172,18254,18207,18389,18438,18413,18428,
            18635,18565,18693,18742,18755,18821,18864,18937,19197,19068,19186,19301,19422,19320,19420,19559,
            19569,19639,19808,19718,19926,20026,20075,20145,20317,20370,20353,20446,20571,20488,20460,20513,
            20634,20777,20961,21067,21172,21266,21078,21077,21412,21311,21375,21545,21590,21605,21710,21745,
            21984,21943,21873,21924,21907,21942,21996,22049,22191,22175,22206,22232,22386,22439,22505,22484,
            22712,22747,22778,22831,23015,22899,22927,23051,22904,22957,23131,23182,23261,23368,23468,23378,
            23685,23736,23762,23820,23946,23888,24000,24051,24128,24131,24157,24105,24244,24409,24483,24520,
            24641,24633,24617,24748,24899,24829,24901,24893,24998,25082,25208,25245,25319,25286,25314,25357,
            25601,25638,25680,25703,25823,25866,25897,25858,26004,25996,26091,26094,26175,26249,26288,26214,
            26463,26524,26449,26523,26597,26645,26842,26940,26896,26964,27059,27022,27169,27220,27199,27216,
            27428,27360,27492,27543,27562,27433,27412,27400,27623,27719,27911,28028,27895,27970,28151,28071,
            28337,
        };
        internal static int QnWeightedBound(int rows)=>WeightedWork.Span[rows];
        private int ScaleQn(ref DslExecutionBudget b,out MathErrorCode e)
        {
            int h=n/2+1,k=h*(h-1)/2,v=n*(n-1)/2,full=v;
            for(int pass=0;pass<full;pass++)
            {
                if(!BrPay("active",6L*n+16,ref b,audit)){e=MathErrorCode.BudgetExceeded;return 0;}
                int count=0;for(int i=0;i<n;i++){if((i&63)==0)b.ThrowIfCancellationRequested();if(left[i]<=right[i])rows[count++]=i;}
                if(count==0)break;
                long cmp=8L*n+QnWeightedBound(count);
                if(!BrPay("selection",cmp*((small?12:256)+16L)+48L*n+40,ref b,audit)){e=MathErrorCode.BudgetExceeded;return 0;}
                int pivot=Weighted(rows[..count],v/2+1,ref b);
                int j=1,jj=1,lt=0,le=0;
                for(int i=0;i<n;i++)
                {
                    j=Math.Max(j,i+1);jj=Math.Max(jj,i+1);
                    while(j<n&&Compare(Pair(idx[i],idx[j]),pivot,1,ref b)<0)j++;
                    while(jj<n&&Compare(Pair(idx[i],idx[jj]),pivot,1,ref b)<=0)jj++;
                    lt+=j-i-1;le+=jj-i-1;
                }
                audit?.ScaleRank("Qn-pass",k,lt,le,pivot&RobustRowMask,pivot>>RobustRowBits);if(lt<k&&k<=le){e=MathErrorCode.None;return pivot;}
                bool lower=k<=lt;j=1;int next=0;
                for(int i=0;i<n;i++)
                {
                    j=Math.Max(j,i+1);
                    while(j<n&&Compare(Pair(idx[i],idx[j]),pivot,1,ref b)<(lower?0:1))j++;
                    if(lower)right[i]=Math.Min(right[i],j-1);else left[i]=Math.Max(left[i],j);
                    next+=Math.Max(0,right[i]-left[i]+1);
                }
                if(next>=v)break;v=next;
            }
            e=MathErrorCode.ConvergenceFailure;return 0;
        }
        private int ScaleSn(ref DslExecutionBudget b,out MathErrorCode e)
        {
            int k=n/2+1;int cost=small?12:256;
            if(!BrPay("partitions",(long)n*((3*cost+24)*(LogCeil(n+1)+1)+16),ref b,audit)){e=MathErrorCode.BudgetExceeded;return 0;}
            for(int i=0;i<n;i++)
            {
                b.ThrowIfCancellationRequested();int ls=i+1,rs=n-1-i,lo=Math.Max(0,k-rs),hi=Math.Min(k,ls);
                for(;;)
                {
                    if(lo>hi){e=MathErrorCode.ConvergenceFailure;return 0;}
                    int a=(lo+hi)/2,c=k-a;
                    int lm=a>0?Pair(idx[i-a+1],idx[i]):-1,rm=c>0?Pair(idx[i],idx[i+c]):-1;
                    if(a>0&&c<rs&&Compare(lm,Pair(idx[i],idx[i+c+1]),1,ref b)>0){hi=a-1;continue;}
                    if(c>0&&a<ls&&Compare(rm,Pair(idx[i-a],idx[i]),1,ref b)>0){lo=a+1;continue;}
                    rows[i]=rm<0||lm>=0&&Compare(lm,rm,1,ref b)>=0?lm:rm;audit?.ScaleRank("Sn-inner",idx[i],k,k,rows[i]&RobustRowMask,rows[i]>>RobustRowBits);break;
                }
            }
            if(!Sort(rows,1,ref b)){e=MathErrorCode.BudgetExceeded;return 0;}
            e=MathErrorCode.None;return rows[(n+1)/2-1];
        }
        private static double SaQnHybridCorrectionV1(int n)=>n switch{2=>.399356,3=>.99365,4=>.51321,5=>.84401,6=>.61220,7=>.85877,8=>.66993,9=>.87344,10=>.72014,11=>.88906,12=>.75743,_=>n/(n+(n%2==1?1.4:3.8))};
        internal MathResult<decimal> Run(bool qn,ref DslExecutionBudget b)
        {
            if(!Sort(idx,0,ref b))return MathResult<decimal>.Fail(MathErrorCode.BudgetExceeded);
            MathErrorCode e;int pair=qn?ScaleQn(ref b,out e):ScaleSn(ref b,out e);
            if(e!=MathErrorCode.None)return MathResult<decimal>.Fail(e);
            if(!BrPay("scale-finish",24,ref b,audit))return MathResult<decimal>.Fail(MathErrorCode.BudgetExceeded);
            decimal lo=x[pair&RobustRowMask],hi=x[pair>>RobustRowBits];
            audit?.ScaleRank(qn?"Qn-result":"Sn-result",n,0,0,pair&RobustRowMask,pair>>RobustRowBits);double raw=lo<0&&hi>0?(double)hi-(double)lo:(double)(hi-lo);
            double correction=qn?SaQnHybridCorrectionV1(n):n switch{2=>.743,3=>1.851,4=>.954,5=>1.351,6=>.993,7=>1.198,8=>1.005,9=>1.131,_=>n%2==0?1:n/(n-.9)};
            return DslElementaryMath.NarrowDouble(raw*correction*(qn?2.21914:1.1926));
        }
    }

    // Signed length is separate from the base-2^32 digits. No BigInteger or per-cell heap.
    private static class BrNat
    {
        internal static int Len(ReadOnlySpan<uint> a)=>Math.Abs((int)a[0]);
        internal static int Sign(ReadOnlySpan<uint> a)=>Math.Sign((int)a[0]);
        internal static int Bits(ReadOnlySpan<uint> a){int n=Len(a);return n==0?0:32*n-BitOperations.LeadingZeroCount(a[n]);}
        internal static void Head(Span<uint> a,int n,int s)=>a[0]=unchecked((uint)(s<0?-n:n));
        internal static void Norm(Span<uint> a,int n,int s){while(n>0&&a[n]==0)n--;Head(a,n,s);}
        internal static void Neg(Span<uint> a)=>a[0]=unchecked((uint)-(int)a[0]);
        internal static void Set(Span<uint> a,UInt128 v,int s=1)
        {
            int i=0;while(v!=0){a[++i]=(uint)v;v>>=32;}Head(a,i,s);
        }
        internal static void Copy(Span<uint> a,ReadOnlySpan<uint> v)=>v[..(Len(v)+1)].CopyTo(a);
        internal static UInt128 As128(ReadOnlySpan<uint> a)
        {
            int n=Len(a);if(n>4)throw new InvalidOperationException("BR numerator width");
            UInt128 v=0;for(int i=n;i>=1;i--)v=(v<<32)|a[i];return v;
        }
        internal static Int128 Signed128(ReadOnlySpan<uint> a)=>Sign(a)<0?-(Int128)As128(a):(Int128)As128(a);
        internal static void From128(Span<uint> a,Int128 v)=>Set(a,(UInt128)(v<0?-v:v),v<0?-1:1);
        internal static int MagCmp(scoped ReadOnlySpan<uint> a,scoped ReadOnlySpan<uint> b,ref DslExecutionBudget budget)
        {
            budget.ThrowIfCancellationRequested();int n=Len(a),m=Len(b);if(n!=m)return n.CompareTo(m);
            for(int i=n;i>0;i--){if((i&31)==0)budget.ThrowIfCancellationRequested();if(a[i]!=b[i])return a[i]<b[i]?-1:1;}return 0;
        }
        internal static int Cmp(scoped ReadOnlySpan<uint> a,scoped ReadOnlySpan<uint> b,ref DslExecutionBudget budget)
        {int s=Sign(a),t=Sign(b);return s!=t?s.CompareTo(t):s*MagCmp(a,b,ref budget);}
        internal static void Add(scoped Span<uint> a,scoped ReadOnlySpan<uint> b,int factor,ref DslExecutionBudget budget)
        {
            budget.ThrowIfCancellationRequested();int sa=Sign(a),sb=Sign(b)*factor;if(sb==0)return;
            int n=Len(a),m=Len(b),h=Math.Max(n,m);
            if(sa==0){Copy(a,b);Head(a,m,sb);return;}
            if(sa==sb)
            {
                ulong c=0;for(int i=1;i<=h;i++){if((i&31)==0)budget.ThrowIfCancellationRequested();c+=(i<=n?a[i]:0UL)+(i<=m?b[i]:0UL);a[i]=(uint)c;c>>=32;}
                if(c!=0)a[++h]=(uint)c;Head(a,h,sa);return;
            }
            int cmp=MagCmp(a,b,ref budget);if(cmp==0){a[0]=0;return;}
            ulong borrow=0;
            for(int i=1;i<=h;i++)
            {
                if((i&31)==0)budget.ThrowIfCancellationRequested();ulong u=i<=n?a[i]:0UL,v=i<=m?b[i]:0UL;if(cmp<0)(u,v)=(v,u);
                v+=borrow;a[i]=unchecked((uint)(u-v));borrow=u<v?1UL:0UL;
            }
            Norm(a,h,cmp>0?sa:sb);
        }
        internal static void Mul(scoped Span<uint> dest,scoped ReadOnlySpan<uint> a,scoped ReadOnlySpan<uint> b,ref DslExecutionBudget budget)
        {
            int n=Len(a),m=Len(b);if(n==0||m==0){dest[0]=0;return;}
            dest.Slice(1,n+m).Clear();
            for(int i=1;i<=n;i++)
            {
                ulong carry=0;
                for(int j=1;j<=m;j++)
                {
                    if((j&31)==1)budget.ThrowIfCancellationRequested();
                    int k=i+j-1;ulong x=(ulong)a[i]*b[j]+dest[k]+carry;dest[k]=(uint)x;carry=x>>32;
                }
                dest[i+m]=(uint)carry;
            }
            Norm(dest,n+m,Sign(a)*Sign(b));
        }
        internal static void Scale(scoped Span<uint> a,uint factor,ref DslExecutionBudget b)
        {
            int n=Len(a);if(factor==0||n==0){a[0]=0;return;}int s=Sign(a);ulong carry=0;
            for(int i=1;i<=n;i++){if((i&31)==1)b.ThrowIfCancellationRequested();ulong v=(ulong)a[i]*factor+carry;a[i]=(uint)v;carry=v>>32;}
            if(carry!=0)a[++n]=(uint)carry;Head(a,n,s);
        }
        internal static uint DivSmall(Span<uint> a,uint d)
        {
            int n=Len(a),s=Sign(a);ulong rem=0;
            for(int i=n;i>0;i--){ulong v=(rem<<32)|a[i];a[i]=(uint)(v/d);rem=v%d;}
            Norm(a,n,s);return(uint)rem;
        }
        internal static uint Mod(scoped ReadOnlySpan<uint> a,uint d,ref DslExecutionBudget b)
        {
            ulong rem=0;for(int i=Len(a);i>0;i--){if((i&31)==0)b.ThrowIfCancellationRequested();rem=((rem<<32)|a[i])%d;}
            return rem==0||Sign(a)>=0?(uint)rem:d-(uint)rem;
        }
        internal static void Shift(scoped Span<uint> a,int shift,ref DslExecutionBudget b)
        {
            if(shift==0||a[0]==0)return;
            int words=shift/32,bits=shift%32,n=Len(a),s=Sign(a);
            if(words!=0){a.Slice(1,n).CopyTo(a[(1+words)..]);a.Slice(1,words).Clear();}
            int len=n+words;
            if(bits!=0){ulong c=0;for(int i=words+1;i<=len;i++){if((i&31)==0)b.ThrowIfCancellationRequested();ulong v=((ulong)a[i]<<bits)|c;a[i]=(uint)v;c=v>>32;}if(c!=0)a[++len]=(uint)c;}
            Head(a,len,s);
        }
        // Max active length is 107 words in final conversion and 9 in
        // compact128's restoring division. Each separate sweep polls first.
        private static int DivideCompare(scoped ReadOnlySpan<uint> a,scoped ReadOnlySpan<uint> z,ref DslExecutionBudget b)
        {
            b.ThrowIfCancellationRequested();int n=Len(a),m=Len(z);if(n!=m)return n.CompareTo(m);
            for(int i=n;i>0;i--)if(a[i]!=z[i])return a[i]<z[i]?-1:1;
            return 0;
        }
        private static void SubtractKnownPositive(scoped Span<uint> a,scoped ReadOnlySpan<uint> z,ref DslExecutionBudget b)
        {
            b.ThrowIfCancellationRequested();int n=Len(a),m=Len(z);ulong borrow=0;
            for(int i=1;i<=n;i++)
            {
                ulong left=a[i],right=i<=m?z[i]:0UL;
                right+=borrow;a[i]=unchecked((uint)(left-right));borrow=left<right?1UL:0UL;
            }
            Norm(a,n,1);
        }
        private static void HalfPositive(scoped Span<uint> a,ref DslExecutionBudget b)
        {
            b.ThrowIfCancellationRequested();int n=Len(a);uint carry=0;
            for(int i=n;i>0;i--){uint v=a[i];a[i]=(v>>1)|carry;carry=v<<31;}
            if(n>0&&a[n]==0)n--;Head(a,n,1);
        }
        // Computes |x| / |den| and leaves exact remainder in x. tmp is a shifted divisor.
        internal static UInt128 Quot(scoped Span<uint> x,scoped ReadOnlySpan<uint> den,scoped Span<uint> tmp,ref DslExecutionBudget b)
        {
            int shift=Bits(x)-Bits(den);if(shift<0)return 0;
            Copy(tmp,den);Head(tmp,Len(tmp),1);Shift(tmp,shift,ref b);Head(x,Len(x),1);UInt128 q=0;
            for(int bit=shift;bit>=0;bit--)
            {
                b.ThrowIfCancellationRequested();q<<=1;
                if(DivideCompare(x,tmp,ref b)>=0){SubtractKnownPositive(x,tmp,ref b);q|=1;}
                HalfPositive(tmp,ref b);
            }
            return q;
        }
        internal static uint Ten(int n)=>n switch{0=>1,1=>10,2=>100,3=>1000,4=>10000,5=>100000,6=>1000000,7=>10000000,8=>100000000,9=>1000000000,_=>throw new ArgumentOutOfRangeException(nameof(n))};
        internal static void Scale10(scoped Span<uint> a,int e,ref DslExecutionBudget b)
        {
            while(e>0){int c=Math.Min(e,9);Scale(a,Ten(c),ref b);e-=c;}
            while(e<0){int c=Math.Min(-e,9);if(DivSmall(a,Ten(c))!=0)throw new InvalidOperationException("BR nonintegral gauge");e+=c;}
        }
        internal static UInt128 Raw(decimal v,scoped Span<int> z,out int e)
        {decimal.GetBits(v,z);e=-((z[3]>>16)&255);return ((UInt128)(uint)z[2]<<64)|((ulong)(uint)z[1]<<32)|(uint)z[0];}
        internal static void Load(scoped Span<uint> a,decimal v,int q,ref DslExecutionBudget b)
        {
            Span<int> z=stackalloc int[4];var mag=Raw(v,z,out int e);
            Set(a,mag,z[3]<0?-1:1);if(mag!=0)Scale10(a,e-q,ref b);
        }
        private static void Strip(ref UInt128 v,ref int e,int n)
        {uint t=Ten(n);if(v%t==0){v/=t;e+=n;}}
        internal static int Canon(ref UInt128 v,int e)
        {
            if(v==0)return 0;
            Strip(ref v,ref e,9);Strip(ref v,ref e,9);Strip(ref v,ref e,9);
            Strip(ref v,ref e,8);Strip(ref v,ref e,4);Strip(ref v,ref e,2);Strip(ref v,ref e,1);return e;
        }
        internal static int Decade(UInt128 v,int e)
        {
            if(v==0)return 0;
            int bits=128-(int)UInt128.LeadingZeroCount(v);
            int t=((bits-1)*1233)>>12;
            UInt128 pow=Pow10(t+1);
            return e+t+(v>=pow?1:0);
        }
        internal static UInt128 Pow10(int exponent)
        {
            UInt128 pow=1;
            while(exponent>0){int k=Math.Min(exponent,9);pow*=Ten(k);exponent-=k;}
            return pow;
        }
        // Final original-unit exponent may require up to 56 decimal places.
        // Three <=19-place fixed-word products suffice without affecting the
        // source-read contract, where <=9-place chunks remain mandatory.
        internal static void ScaleOutput(scoped Span<uint> a,int exponent,ref DslExecutionBudget b)
        {
            if(exponent<=0||a[0]==0)return;
            while(exponent>0)
            {
                b.ThrowIfCancellationRequested();int k=Math.Min(exponent,19),n=Len(a),s=Sign(a);
                ulong factor=(ulong)Pow10(k),carry=0;
                for(int i=1;i<=n;i++)
                {
                    UInt128 v=(UInt128)a[i]*factor+carry;a[i]=(uint)v;carry=(ulong)(v>>32);
                }
                if(carry!=0){a[++n]=(uint)carry;carry>>=32;if(carry!=0)a[++n]=(uint)carry;}
                Head(a,n,s);exponent-=k;
            }
        }
        internal static double Ratio(scoped Span<uint> a,scoped Span<uint> den,scoped Span<uint> tmp,ref DslExecutionBudget b)
        {
            if(a[0]==0)return 0;
            bool neg=Sign(a)<0;Head(a,Len(a),1);int exp=Bits(a)-Bits(den);
            if(exp>=0){Copy(tmp,den);Shift(tmp,exp,ref b);if(DivideCompare(a,tmp,ref b)<0)exp--;}
            else{Copy(tmp,a);Shift(tmp,-exp,ref b);if(DivideCompare(tmp,den,ref b)<0)exp--;}
            if(exp>1023)return neg?double.NegativeInfinity:double.PositiveInfinity;
            if(exp < -1075)return neg?BitConverter.UInt64BitsToDouble(1UL<<63):0;
            int shift=exp>=-1022?52-exp:1074;
            if(shift>=0)Shift(a,shift,ref b);else Shift(den,-shift,ref b);
            ulong q=(ulong)Quot(a,den,tmp,ref b);Shift(a,1,ref b);int cmp=DivideCompare(a,den,ref b);
            if(cmp>0||cmp==0&&(q&1)!=0)q++;
            ulong raw;
            if(exp< -1022)raw=q;
            else{if(q==(1UL<<53)){q>>=1;exp++;}raw=((ulong)(exp+1023)<<52)|(q&0xfffffffffffffUL);}
            return BitConverter.UInt64BitsToDouble(raw|(neg?1UL<<63:0));
        }
    }

    // Optional internal observer for per-call evidence; never allocated in an ordinary kernel call.
    internal abstract class RobustAudit
    {
        internal virtual void Booking(string phase,long raw,int before,int after,bool ok){}
        internal virtual void Qr(int cols,ReadOnlySpan<double> matrix,int before,int after,MathErrorCode error){}
        internal virtual void Layout(int lane,int logical,int physical,int words,int bits){}
        internal virtual void Stage(int step,int k,ReadOnlySpan<uint> delta){}
        internal virtual void Cell(int step,int slot,int direction,int row,int basic,ReadOnlySpan<uint> v){}
        internal virtual void Price(int step,int globalId,ReadOnlySpan<uint> rc){}
        internal virtual void Exchange(int step,int enter,int leave,int row){}
        internal virtual void Crt(int stage,int role,int basis,int h,int index,uint prime,uint residue){}
        internal virtual void FinishRead(int basic,int order){}
        internal virtual void NarrowBits(int coefficient,ulong bits){}
        internal virtual void Poll(string where){}
        internal virtual void ScaleRank(string stage,int key,int low,int high,int a,int b){}
    }
    private static MathResult<DslArrayHandle> BrFail(MathErrorCode e)=>MathResult<DslArrayHandle>.Fail(e);
    private static bool BrPay(string name,long raw,ref DslExecutionBudget b,RobustAudit? audit)
    {
        int prior=b.RemainingOps;bool ok=b.TryConsumeOps(Math.Min(RobustMaxRaw,raw));
        audit?.Booking(name,raw,prior,b.RemainingOps,ok);return ok;
    }
    private static int BrCe(long x,int d)=>checked((int)((x+d-1)/d));
    private static int BrLog(ulong x)=>x<=1?0:64-BitOperations.LeadingZeroCount(x-1);
    private static ulong BrFact(int d)=>d switch{0=>1,1=>1,2=>2,3=>6,4=>24,5=>120,6=>720,7=>5040,8=>40320,9=>362880,10=>3628800,11=>39916800,12=>479001600,13=>6227020800,14=>87178291200,15=>1307674368000,16=>20922789888000,17=>355687428096000,_=>throw new ArgumentOutOfRangeException(nameof(d))};
    private static int BrW(int n,int p)=>checked(BrCe(190*(p+1)+BrLog(BrFact(p+1))+220+BrLog((uint)n+1)+4,32)+2);
    private static long BrA(int w)=>checked(8L*w+8);
    private static long BrM(int w)=>checked(16L*w*w+16L*w+8);
    internal static int RobustLogicalBytes(int n,int p,bool wideTable)
        =>checked((wideTable?16:8)*(n+2)*(p+2)+112*BrW(n,p)+4*(p+1)*(p+1)+768);
    internal static MathResult<DslArrayHandle> RobQuantileReg(scoped ReadOnlySpan<decimal> y,scoped ReadOnlySpan<decimal> x,
        decimal rows,decimal cols,decimal tau,ref DslExecutionBudget budget,ref DslArrayArena arena)
        =>RobQuantileRegCore(y,x,rows,cols,tau,ref budget,ref arena,null,0);
    internal static MathResult<DslArrayHandle> RobQuantileRegCore(scoped ReadOnlySpan<decimal> y,scoped ReadOnlySpan<decimal> x,
        decimal rows,decimal cols,decimal tau,ref DslExecutionBudget budget,ref DslArrayArena arena,RobustAudit? audit,int initialCount)
    {
        budget.ThrowIfCancellationRequested();
        if(!DslMathValidation.TryReadInt32InRange(rows,1,DslArrayArena.MaxArrayLength,out int n)||
           !DslMathValidation.TryReadInt32InRange(cols,1,DslLinearAlgebraMath.MaxMatrixDim-1,out int c)||
           checked((long)n*c)>DslArrayArena.MaxArrayLength||x.Length>DslArrayArena.MaxArrayLength||y.Length>DslArrayArena.MaxArrayLength)return BrFail(MathErrorCode.DomainError);
        if(x.Length!=(long)n*c||y.Length!=n)return BrFail(MathErrorCode.DimensionMismatch);
        int p=c+1;if(n<=p||tau<=0||tau>=1)return BrFail(MathErrorCode.DomainError);
        var e=BrRank(x,n,p,ref budget,audit);if(e!=MathErrorCode.None)return BrFail(e);
        Span<sbyte> scales=stackalloc sbyte[2*(p+1)];var quantum=scales[..(p+1)];var decade=scales[(p+1)..];
        int w=BrW(n,p);
        e=BrPrep(x,y,n,p,quantum,decade,w,tau,ref budget,audit,out int bits,out UInt128 T,out UInt128 pos);
        if(e!=MathErrorCode.None)return BrFail(e);
        int tbits=128-(int)UInt128.LeadingZeroCount(T);
        int lane=bits<=62&&bits+tbits+BrLog((uint)n+1)+1<=125?0:
            bits<=125&&RobustLogicalBytes(n,p,true)<=RobustMaxBytes?1:2;
        int logical=RobustLogicalBytes(n,p,lane==1);
        // The 768-byte bookkeeping region is shared by the stack scale/maps and the staged decimals.
        byte[] pool=LargeBufferPool<byte>.Rent(logical-768);
        try
        {
            audit?.Layout(lane,logical,pool.Length,w,bits);
            Span<short> maps=stackalloc short[3*p];Span<byte> masks=stackalloc byte[p];
            scoped BrSolver solver=new BrSolver(x,y,n,p,lane,bits,w,T,pos,quantum,decade,maps,masks,pool.AsSpan(0,logical-768),audit,initialCount);
            Span<decimal> staged=stackalloc decimal[p];scoped DslExecutionBudget scopedBudget=budget;
            try {e=solver.Run(ref scopedBudget,staged);}
            finally{budget.RemainingOps=scopedBudget.RemainingOps;budget.LastError=scopedBudget.LastError;}
            if(e!=MathErrorCode.None)return BrFail(e);
            if(!arena.TryAllocate(p,out DslArrayHandle h,out Span<decimal> dst))return BrFail(MathErrorCode.BudgetExceeded);
            staged.CopyTo(dst);return MathResult<DslArrayHandle>.Ok(h);
        }
        finally{LargeBufferPool<byte>.Return(pool,clearArray:false);}
    }
    private static MathErrorCode BrRank(scoped ReadOnlySpan<decimal> x,int n,int p,ref DslExecutionBudget b,RobustAudit? audit)
    {
        if(!BrPay("qr-copy",checked(2L*n*p),ref b,audit))return MathErrorCode.BudgetExceeded;
        var arr=LargeBufferPool<double>.Rent(n*p);
        try
        {
            var mat=arr.AsSpan(0,n*p);
            var rows=mat;var source=x;int predictors=p-1;
            while(!source.IsEmpty)
            {
                b.ThrowIfCancellationRequested();
                rows[0]=1;
                // Fixed widths 2..16: no cell-wise row product, offset or intercept branch.
                switch(p)
                {
                    case 16: rows[15]=(double)source[14]; goto case 15;
                    case 15: rows[14]=(double)source[13]; goto case 14;
                    case 14: rows[13]=(double)source[12]; goto case 13;
                    case 13: rows[12]=(double)source[11]; goto case 12;
                    case 12: rows[11]=(double)source[10]; goto case 11;
                    case 11: rows[10]=(double)source[9]; goto case 10;
                    case 10: rows[9]=(double)source[8]; goto case 9;
                    case 9: rows[8]=(double)source[7]; goto case 8;
                    case 8: rows[7]=(double)source[6]; goto case 7;
                    case 7: rows[6]=(double)source[5]; goto case 6;
                    case 6: rows[5]=(double)source[4]; goto case 5;
                    case 5: rows[4]=(double)source[3]; goto case 4;
                    case 4: rows[3]=(double)source[2]; goto case 3;
                    case 3: rows[2]=(double)source[1]; goto case 2;
                    case 2: rows[1]=(double)source[0]; break;
                }
                rows=rows[p..];source=source[predictors..];
            }
            int before=b.RemainingOps;var er=CompactQr(mat,Span<double>.Empty,n,p,Span<double>.Empty,0,ref b);
            audit?.Qr(p,mat,before,b.RemainingOps,er);return er;
        }
        finally{LargeBufferPool<double>.Return(arr,clearArray:false);}
    }
    private static decimal BrDecimal(scoped ReadOnlySpan<decimal> x,scoped ReadOnlySpan<decimal> y,int row,int group,int p)
        =>group==p?y[row]:group==0?1m:x[row*(p-1)+group-1];
    private static MathErrorCode BrPrep(scoped ReadOnlySpan<decimal> x,scoped ReadOnlySpan<decimal> y,int n,int p,
        scoped Span<sbyte> q,scoped Span<sbyte> scale,int w,decimal tau,ref DslExecutionBudget b,RobustAudit? audit,out int bits,out UInt128 T,out UInt128 pos)
    {
        bits=0;T=pos=0;
        int f=n*p;if(!BrPay("metadata",checked(8L*f+4*p),ref b,audit))return MathErrorCode.BudgetExceeded;
        Span<int> dec=stackalloc int[4];int a=0;
        foreach(decimal v in x){b.ThrowIfCancellationRequested();a+=BrNat.Raw(v,dec,out _)<=long.MaxValue?1:0;}
        foreach(decimal v in y){b.ThrowIfCancellationRequested();a+=BrNat.Raw(v,dec,out _)<=long.MaxValue?1:0;}
        if(!BrPay("canonical",checked(64L*a+256L*(f-a)+16*p+4),ref b,audit))return MathErrorCode.BudgetExceeded;
        q[0]=scale[0]=0;
        for(int g=1;g<=p;g++)
        {
            int least=int.MaxValue;decimal max=0;
            for(int i=0;i<n;i++)
            {
                if((i&7)==0)b.ThrowIfCancellationRequested();decimal v=BrDecimal(x,y,i,g,p);
                UInt128 m=BrNat.Raw(v,dec,out int ex);if(m==0)continue;
                least=Math.Min(least,BrNat.Canon(ref m,ex));max=Math.Max(max,Math.Abs(v));
            }
            q[g]=checked((sbyte)(least==int.MaxValue?0:least));UInt128 mm=BrNat.Raw(max,dec,out int ee);scale[g]=checked((sbyte)BrNat.Decade(mm,ee));
        }
        pos=BrNat.Raw(tau,dec,out int tauExp);int ts=BrNat.Canon(ref pos,tauExp);T=BrNat.Pow10(-ts);
        ulong fac=BrFact(p+1);int lg=BrLog(fac);long raw=checked(440L*f+32*p+64);
        for(int i=0;i<p;i++){int l=BrCe(190*i+lg+1,32);raw=checked(raw+96*l+16*(l+6)+8);}
        if(!BrPay("height",raw,ref b,audit))return MathErrorCode.BudgetExceeded;
        Span<uint> ss=stackalloc uint[2*w+14];var s=ss[..w];var tmp=ss.Slice(w,w);var maxG=ss.Slice(2*w,7);var src=ss.Slice(2*w+7,7);
        BrNat.Set(s,fac);
        for(int g=1;g<=p;g++)
        {
            BrNat.Set(maxG,1);
            for(int i=0;i<n;i++)
            {
                b.ThrowIfCancellationRequested();BrNat.Load(src,BrDecimal(x,y,i,g,p),q[g],ref b);BrNat.Head(src,BrNat.Len(src),1);
                if(BrNat.MagCmp(src,maxG,ref b)>0)BrNat.Copy(maxG,src);
            }
            BrNat.Mul(tmp,s,maxG,ref b);BrNat.Copy(s,tmp);
        }
        bits=BrNat.Bits(s);return MathErrorCode.None;
    }

    private ref struct BrSolver
    {
        private readonly ReadOnlySpan<decimal> x,y;
        private readonly int n,p,lane,B,W,g,w,d,stride,coefEnd,positiveEnd;
        private readonly UInt128 pos,negCost;
        private Int128 compactDelta;
        private readonly ReadOnlySpan<sbyte> q,decade;
        private readonly Span<short> J,Z,at;
        private readonly Span<byte> mask;
        private readonly Span<byte> table;
        private readonly Span<uint> work,mod;
        private readonly RobustAudit? audit;
        private int step,k,detSign,enter,slot,orient;
        private static readonly uint[] RobustPrimes=[1073741789,1073741783,1073741741,1073741723,1073741719,1073741717,1073741689,1073741671,1073741663,1073741651,1073741621,1073741567,1073741561,1073741527,1073741503,1073741477,1073741467,1073741441,1073741419,1073741399,1073741387,1073741381,1073741371,1073741329,1073741311,1073741309,1073741287,1073741237,1073741213,1073741197,1073741189,1073741173,1073741101,1073741077,1073741047,1073740963,1073740951,1073740933,1073740909,1073740879,1073740853,1073740847,1073740819,1073740807,1073740793,1073740783,1073740781,1073740697,1073740693,1073740691,1073740649,1073740609,1073740571,1073740567,1073740543,1073740541,1073740537,1073740529,1073740523,1073740517,1073740501,1073740489,1073740477,1073740463,1073740439,1073740403,1073740391,1073740379,1073740249,1073740201,1073740189,1073740183,1073740177,1073740163,1073740147,1073740139,1073740133,1073740127,1073740123,1073740079,1073740067,1073740061,1073740049,1073740013,1073739983,1073739949,1073739937,1073739917,1073739911,1073739893,1073739883,1073739881,1073739859,1073739853,1073739817,1073739767,1073739749,1073739739,1073739721,1073739683,1073739679,1073739649,1073739631,1073739619,1073739617,1073739599,1073739577,1073739559,1073739523,1073739493,1073739473,1073739451,1073739449,1073739437,1073739421,1073739379,1073739367,1073739361,1073739353,1073739347];
        internal BrSolver(ReadOnlySpan<decimal> xs,ReadOnlySpan<decimal> ys,int nn,int pp,int mode,int bits,int limbW,
            UInt128 t,UInt128 pw,ReadOnlySpan<sbyte> qq,ReadOnlySpan<sbyte> sc,Span<short> maps,Span<byte> flags,Span<byte> buffer,RobustAudit? obs,int first)
        {
            x=xs;y=ys;n=nn;p=pp;d=p+1;stride=d+1;coefEnd=p+p;positiveEnd=coefEnd+n;lane=mode;B=bits;W=limbW;pos=pw;negCost=t-pos;compactDelta=1;q=qq;decade=sc;
            w=BrCe(checked(B+1),32);g=BrCe(checked(B+128-(int)UInt128.LeadingZeroCount(t)+BrLog((uint)n+1)+2),32);
            J=maps[..p];Z=maps.Slice(p,p);at=maps.Slice(2*p,p);mask=flags;
            int tb=(mode==1?16:8)*(n+2)*(p+2);table=buffer[..tb];work=MemoryMarshal.Cast<byte,uint>(buffer.Slice(tb,112*W));
            mod=MemoryMarshal.Cast<byte,uint>(buffer[(tb+112*W)..]);audit=obs;step=first;k=0;detSign=1;enter=-1;slot=-1;orient=0;
        }
        private Span<uint> S(int i)=>i<16?work.Slice(i*W,W):work.Slice((16+2*(i-16))*W,2*W);
        private int Idx(int r,int c)=>r*stride+c;
        private Int128 Read(int r,int c)=>lane==1?MemoryMarshal.Cast<byte,Int128>(table)[Idx(r,c)]:MemoryMarshal.Cast<byte,long>(table)[Idx(r,c)];
        private void Put(int r,int c,Int128 v)
        {if(lane==1)MemoryMarshal.Cast<byte,Int128>(table)[Idx(r,c)]=v;else MemoryMarshal.Cast<byte,long>(table)[Idx(r,c)]=checked((long)v);}
        private int Basic(int r)=>(int)Read(r,d);
        private int Dir(int j)=>(int)Read(n,j);
        private int Resid(int id)=>(id-coefEnd)%n;
        private int Sign(int id)=>id<p||id>=coefEnd&&id<positiveEnd?1:-1;
        private int Mate(int id)=>id<p?id+p:id<coefEnd?id-p:id<positiveEnd?id+n:id-n;
        private UInt128 Weight(int id)=>id<coefEnd?0:id<positiveEnd?pos:negCost;
        private long PriceC()=>checked(8L*n*p+18*p+6*n+16+(lane==1?(n*p+2*p+n)*(BrM(g)+BrA(g)):0));
        private long PivotC()=>checked(20L*n*(p+1)+22*n+12*p+40+(lane==1?
            (n-1L)*p*(2*BrM(w)+BrA(2*w)+(B+1L)*(12*(2*w+1)+8)+32*(2*w+1))+n*(2*BrM(w)+BrA(2*w)):0));
        private long Dh(int h)
        {
            if(h==0)return 1;int bh=Math.Min(B,checked(190*h+BrLog(BrFact(h))+1)),wh=BrCe(checked(bh+1),32);
            if(h==1)return 384+16*wh+16;
            if(h<=3)return checked((long)BrFact(h)*(h*(384+BrM(wh))+BrA(wh))+64L*(h+1)*(h+1));
            int m=BrCe(checked(bh+1),29),wc=checked(BrCe(30*m,32)+1);return checked(m*(512L*h*h+192*h+16*h*h*h+64*wc+384)+64L*(h+1)*(h+1));
        }
        private long MapCost()=>checked(32L*d*d+16*n+64);
        private long C(int kk)=>checked((1L+d*kk)*Dh(kk)+(long)d*(n-kk)*Dh(kk+1)+(n*d+2*p+n)*(BrM(g)+2*BrA(g)+32)+MapCost());
        private void Source(scoped Span<uint> v,int row,int id,ref DslExecutionBudget b)
        {
            if(id<0)BrNat.Load(v,y[row],q[p],ref b);
            else if(id<2*p){int col=id%p;if(col==0)BrNat.Set(v,1);else BrNat.Load(v,x[row*(p-1)+col-1],q[col],ref b);if(Sign(id)<0)BrNat.Neg(v);}
            else BrNat.Set(v,(uint)(Resid(id)==row?1:0),Sign(id));
        }
        private void Term(scoped Span<uint> v,int r,int c,int basic,int dir,ref DslExecutionBudget b)
        {
            int row=r<k?Z[r]:Resid(basic);
            if((basic>=0&&basic<2*p&&J[c]==basic%p)||c==k)Source(v,row,dir,ref b);
            else Source(v,row,J[c],ref b);
        }
        private static uint Inv(uint a,uint prime,ref DslExecutionBudget b)
        {
            uint e=prime-2,r=1;while(e!=0){b.ThrowIfCancellationRequested();if((e&1)!=0)r=(uint)((ulong)r*a%prime);a=(uint)((ulong)a*a%prime);e>>=1;}return r;
        }
        private uint Modular(int h,uint f,ref DslExecutionBudget b)
        {
            uint ret=1;bool neg=false;
            for(int j=0;j<h;j++)
            {
                int piv=j;while(piv<h&&mod[piv*h+j]==0)piv++;if(piv==h)return 0;
                if(piv!=j){for(int l=j;l<h;l++)(mod[piv*h+l],mod[j*h+l])=(mod[j*h+l],mod[piv*h+l]);neg=!neg;}
                uint pv=mod[j*h+j];ret=(uint)((ulong)ret*pv%f);uint inv=Inv(pv,f,ref b);
                for(int i=j+1;i<h;i++)
                {
                    b.ThrowIfCancellationRequested();uint mul=(uint)((ulong)mod[i*h+j]*inv%f);
                    for(int l=j+1;l<h;l++)mod[i*h+l]=(uint)((mod[i*h+l]+(ulong)f-(ulong)mul*mod[j*h+l]%f)%f);
                }
            }
            return neg&&ret!=0?f-ret:ret;
        }
        private void Det(Span<uint> result,int basic,int direction,ref DslExecutionBudget b)
        {
            int h=basic>=2*p?k+1:k;
            if(h==0){BrNat.Set(result,1);return;}
            if(h==1){Term(result,0,0,basic,direction,ref b);return;}
            if(h<=3)
            {
                result[0]=0;
                for(int a=0;a<h;a++)for(int j=0;j<h;j++)if(j!=a)
                {
                    b.ThrowIfCancellationRequested();Term(S(13),0,a,basic,direction,ref b);Term(S(14),1,j,basic,direction,ref b);
                    BrNat.Mul(S(18),S(13),S(14),ref b);
                    if(h==2)BrNat.Add(result,S(18),a==0?1:-1,ref b);
                    else
                    {
                        int c=3-a-j;Term(S(13),2,c,basic,direction,ref b);BrNat.Mul(S(14),S(18),S(13),ref b);
                        BrNat.Add(result,S(14),((int)(a>j?1:0)+(a>c?1:0)+(j>c?1:0))%2==0?1:-1,ref b);
                    }
                }
                return;
            }
            int bh=Math.Min(B,190*h+BrLog(BrFact(h))+1),m=BrCe(bh+1,29);
            var modulus=S(10);var rem=S(11);var tmp=S(12);BrNat.Set(modulus,1);rem[0]=0;
            for(int z=0;z<m;z++)
            {
                uint f=RobustPrimes[z];
                for(int i=0;i<h;i++)for(int j=0;j<h;j++)
                {b.ThrowIfCancellationRequested();Term(S(13),i,j,basic,direction,ref b);mod[i*h+j]=BrNat.Mod(S(13),f,ref b);}
                uint residue=Modular(h,f,ref b);audit?.Crt(step,direction,basic,h,z,f,residue);
                uint corr=(uint)((((ulong)residue+f-BrNat.Mod(rem,f,ref b))%f)*Inv(BrNat.Mod(modulus,f,ref b),f,ref b)%f);
                BrNat.Copy(tmp,modulus);BrNat.Scale(tmp,corr,ref b);BrNat.Add(rem,tmp,1,ref b);BrNat.Scale(modulus,f,ref b);
            }
            BrNat.Copy(tmp,rem);BrNat.Scale(tmp,2,ref b);if(BrNat.MagCmp(tmp,modulus,ref b)>0)BrNat.Add(rem,modulus,-1,ref b);BrNat.Copy(result,rem);
        }
        private void Rebuild(Span<uint> val,int basic,int dir,ref DslExecutionBudget b)
        {Det(val,basic,dir,ref b);if(Sign(basic)*detSign<0)BrNat.Neg(val);}

        private void Fetch(Span<uint> v,int row,int j,ref DslExecutionBudget b)
        {
            var cached=Read(row,j);
            if(lane==2&&cached==long.MinValue)Rebuild(v,Basic(row),j==p?-1:Dir(j),ref b);
            else BrNat.From128(v,cached);
        }
        private bool Maps(ref DslExecutionBudget b)
        {
            k=0;at.Fill(-1);
            // Reuse an exact-integer scratch block as a temporary absence bitset.
            // No row-size list is kept or allocated; it is dead before any determinant.
            var seen=S(8)[..((n+31)>>5)];seen.Clear();
            var data=MemoryMarshal.Cast<byte,long>(table);int offset=d;
            for(int r=0;r<n;r++,offset+=stride)
            {
                b.ThrowIfCancellationRequested();int bj=(int)data[offset];
                if(bj<coefEnd){int j=bj%p;if(at[j]>=0)return false;at[j]=checked((short)r);}
                else {int id=Resid(bj);seen[id>>5]|=1U<<(id&31);}
            }
            for(int j=0;j<p;j++)if(at[j]>=0)J[k++]=checked((short)j);
            int z=0;
            for(int r=0;r<n;r++)
            {
                b.ThrowIfCancellationRequested();
                if((seen[r>>5]&(1U<<(r&31)))==0){if(z>=k)return false;Z[z++]=checked((short)r);}
            }
            return z==k;
        }
        private void Consider(int id,int j,int s,int rc)
        {if(rc<0&&(enter<0||id<enter)){enter=id;slot=j;orient=s;}}
        private void Flag(int j,int s,int id)
        {
            if(j<p&&s!=0)mask[j]|=(byte)(1<<((s>0?0:2)+(id<2*p?0:1)));
        }
        private bool Price64(ref DslExecutionBudget b)
        {
            // All n rows are visited once. Read the basic member and its scalar cost
            // once per row. The p sums live in a pre-existing W-word work slot.
            var sums=MemoryMarshal.Cast<uint,Int128>(S(5))[..p];sums.Clear();
            var t=MemoryMarshal.Cast<byte,long>(table);
            var rows=t[..(n*stride)];var directions=t.Slice(n*stride,p);
            Int128 objective=0,delta=compactDelta;
            if(delta<=0)return false;
            while(!rows.IsEmpty)
            {
                b.ThrowIfCancellationRequested();
                var row=rows[..stride];int bj=(int)row[d];
                Int128 weight;byte kind;
                if(bj<coefEnd){kind=1;weight=0;}
                else{kind=2;weight=(Int128)(bj<positiveEnd?pos:negCost);}
                long rhs=row[p];if(rhs<0)return false;objective+=weight*rhs;
                for(int j=0;j<p;j++)
                {
                    long v=row[j];sums[j]+=weight*v;
                    mask[j]|=(byte)(v>0?kind:v<0?kind<<2:0);
                }
                rows=rows[stride..];
            }
            // The observer is confined to a diagnostic test pass; it performs no
            // production math, can be absent, and no priced numerical cell is changed.
            if(audit!=null)Trace64(t,ref b);
            for(int j=0;j<p;j++)
            {
                int dir=(int)directions[j],mate=Mate(dir);
                Int128 a=(Int128)Weight(dir)*delta-sums[j],am=(Int128)Weight(mate)*delta+sums[j];
                if(a<0){if(enter<0||dir<enter){enter=dir;slot=j;orient=1;}}
                else if(am<0&&(enter<0||mate<enter)){enter=mate;slot=j;orient=-1;}
                if(audit!=null){BrNat.From128(S(3),a);audit.Price(step,dir,S(3));BrNat.From128(S(3),am);audit.Price(step,mate,S(3));}
            }
            return true;
        }
        private void Trace64(scoped ReadOnlySpan<long> t,ref DslExecutionBudget b)
        {
            for(int col=-1;col<p;col++)
            for(int r=0;r<n;r++)
            {
                b.ThrowIfCancellationRequested();int j=col<0?p:col,dir=col<0?-1:Dir(col);
                BrNat.From128(S(3),t[Idx(r,j)]);audit!.Cell(step,col,dir,r,Basic(r),S(3));
            }
        }
        private bool Price(ref DslExecutionBudget b)
        {
            b.ThrowIfCancellationRequested();if(lane==2&&!Maps(ref b))return false;
            if(lane==2){Det(S(0),-1,-2,ref b);detSign=BrNat.Sign(S(0));if(detSign==0)return false;BrNat.Head(S(0),BrNat.Len(S(0)),1);}
            audit?.Stage(step,k,S(0));enter=-1;slot=-1;orient=0;mask.Clear();
            if(lane==0)return Price64(ref b);
            long coefCost=lane==2?Dh(k):0,residCost=lane==2?Dh(k+1):0;
            for(int col=-1;col<p;col++)
            {
                int st=col<0?p:col,dir=col<0?-1:Dir(col);long tagged=0;S(5)[0]=0;
                for(int r=0;r<n;r++)
                {
                    b.ThrowIfCancellationRequested();int bj=Basic(r);var v=S(3);
                    if(lane==2)
                    {
                        Rebuild(v,bj,dir,ref b);
                        if(BrNat.Bits(v)>63){Put(r,st,long.MinValue);tagged=checked(tagged+(bj<coefEnd?coefCost:residCost));}
                        else Put(r,st,BrNat.Signed128(v));
                    }
                    else BrNat.From128(v,Read(r,st));
                    if(col<0&&BrNat.Sign(v)<0)return false;
                    audit?.Cell(step,col,dir,r,bj,v);Flag(st,BrNat.Sign(v),bj);
                    BrNat.Set(S(6),Weight(bj));BrNat.Mul(S(16),v,S(6),ref b);BrNat.Add(S(5),S(16),1,ref b);
                }
                if(lane==2)Put(n+1,st,tagged);
                if(col<0)continue;
                for(int sg=1;sg>=-1;sg-=2)
                {
                    int id=sg==1?dir:Mate(dir);BrNat.Set(S(6),Weight(id));BrNat.Mul(S(16),S(0),S(6),ref b);
                    BrNat.Add(S(16),S(5),-sg,ref b);audit?.Price(step,id,S(16));Consider(id,col,sg,BrNat.Sign(S(16)));
                }
            }
            return true;
        }
        private int Leave(ref DslExecutionBudget b)
        {
            int best=-1;
            if(lane==0)
            {
                Int128 nr=0,dd=0;long bestId=0;
                var rows=MemoryMarshal.Cast<byte,long>(table)[..(n*stride)];
                for(int i=0;i<n;i++,rows=rows[stride..])
                {
                    b.ThrowIfCancellationRequested();
                    Int128 v=(Int128)rows[slot]*orient;if(v<=0)continue;
                    Int128 r=rows[p],l=r*dd,rh=nr*v;long id=rows[d];
                    if(best<0||l<rh||l==rh&&id<bestId){best=i;nr=r;dd=v;bestId=id;}
                }
                return best;
            }
            for(int i=0;i<n;i++)
            {
                b.ThrowIfCancellationRequested();Fetch(S(3),i,p,ref b);Fetch(S(4),i,slot,ref b);
                if(orient<0)BrNat.Neg(S(4));if(BrNat.Sign(S(4))<=0)continue;
                int cmp=-1;
                if(best>=0)
                {
                    BrNat.Mul(S(16),S(3),S(2),ref b);BrNat.Mul(S(17),S(1),S(4),ref b);
                    cmp=BrNat.Cmp(S(16),S(17),ref b);
                }
                if(cmp<0||cmp==0&&Basic(i)<Basic(best)){best=i;BrNat.Copy(S(1),S(3));BrNat.Copy(S(2),S(4));}
            }
            return best;
        }
        private bool Exchange(int row,ref DslExecutionBudget b)
        {
            int leaving=Basic(row);
            if(lane!=2)
            {
                Int128 old=compactDelta,a=Read(row,slot)*orient;
                if(old<=0||a<=0)return false;
                // A direct row span eliminates three repeated index expressions
                // per cell, leaving room for exact-divisibility and width checks.
                if(lane==0)
                {
                    var t=MemoryMarshal.Cast<byte,long>(table);
                    var pivot=t.Slice(row*stride,stride);var rs=t[..(n*stride)];
                    for(int i=0;i<n;i++,rs=rs[stride..])
                    {
                        b.ThrowIfCancellationRequested();if(i==row)continue;
                        var rr=rs[..stride];Int128 h=(Int128)rr[slot]*orient;
                        for(int j=0;j<=p;j++)
                        {
                            if(j==slot)continue;
                            if(!BrFold64(rr[j],a,h,pivot[j],old,B,out Int128 result))return false;
                            rr[j]=(long)result;
                        }
                        rr[slot]=(long)-h;
                    }
                    pivot[slot]=(long)old;
                }
                else
                {
                    var t=MemoryMarshal.Cast<byte,Int128>(table);
                    var pivot=t.Slice(row*stride,stride);var rs=t[..(n*stride)];
                    for(int i=0;i<n;i++,rs=rs[stride..])
                    {
                        b.ThrowIfCancellationRequested();if(i==row)continue;
                        var rr=rs[..stride];Int128 h=rr[slot]*orient;
                        for(int j=0;j<=p;j++)
                        {
                            if(j==slot)continue;
                            if(!BrFold128(rr[j],a,h,pivot[j],S(0),B,S(6),S(7),S(16),S(17),S(18),ref b,out Int128 result))return false;
                            rr[j]=result;
                        }
                        rr[slot]=-h;
                    }
                    pivot[slot]=old;
                }
                compactDelta=a;BrNat.From128(S(0),a);
                if(leaving<coefEnd){at[leaving%p]=-1;k--;}
                if(enter<coefEnd){at[enter%p]=checked((short)row);k++;}
            }
            Put(row,d,enter);Put(n,slot,leaving);audit?.Exchange(step,enter,leaving,row);step++;
            return true;
        }
        internal MathErrorCode Run(ref DslExecutionBudget b,scoped Span<decimal> output)
        {
            long init=checked(16L*n+16*p+32+(lane==2?0:384L*n*p));
            if(!BrPay("init",init,ref b,audit))return MathErrorCode.BudgetExceeded;
            BrNat.Set(S(0),1);at.Fill(-1);
            for(int j=0;j<p;j++)Put(n,j,j);
            for(int i=0;i<n;i++)
            {
                b.ThrowIfCancellationRequested();int sign=y[i]<0?-1:1;Put(i,d,coefEnd+i+(sign<0?n:0));
                if(lane!=2)
                {
                    Put(i,0,sign);
                    for(int j=1;j<=p;j++){Source(S(3),i,j==p?-1:j,ref b);Put(i,j,BrNat.Signed128(S(3))*sign);}
                }
            }
            if(!BrPay("price",lane==2?C(0):PriceC(),ref b,audit))return MathErrorCode.BudgetExceeded;
            for(;;)
            {
                if(!Price(ref b))return MathErrorCode.ConvergenceFailure;
                if(enter<0)break;
                int kinds=(mask[slot]>>(orient>0?0:2))&3;
                if(step>=RobustPivotLimit)return MathErrorCode.ConvergenceFailure;
                long charge;
                if(lane==2)
                {
                    long post=0;int add=enter<2*p?1:0;
                    if((kinds&1)!=0)post=C(k+add-1);
                    if((kinds&2)!=0)post=Math.Max(post,C(k+add));
                    charge=checked((long)Read(n+1,p)+(long)Read(n+1,slot)+n*(2*BrM(w)+6*BrA(2*w)+64)+MapCost()+post);
                }
                else charge=checked(PivotC()+PriceC());
                var er=BrAdmit(charge,kinds,ref b,audit);if(er!=MathErrorCode.None)return er;
                int r=Leave(ref b);if(r<0||!Exchange(r,ref b))return MathErrorCode.ConvergenceFailure;
            }
            int tags=0;if(lane==2)for(int i=0;i<p;i++)if(at[i]>=0&&Read(at[i],p)==long.MinValue)tags++;
            int lout=checked(BrCe(B+190+64,32)+2);long finish=checked(p*(56L*(14*lout+12)+254)+tags*(lane==2?Dh(k):0));
            if(!BrPay("finish",finish,ref b,audit))return MathErrorCode.BudgetExceeded;

            for(int j=0;j<p;j++)
            {
                b.ThrowIfCancellationRequested();var a=S(18);var den=S(19);var tmp=S(20);
                if(at[j]<0)BrNat.Set(a,0);
                else
                {
                    int r=at[j];if(lane==2&&Read(r,p)==long.MinValue)audit?.FinishRead(Basic(r),k);
                    Fetch(S(3),r,p,ref b);BrNat.Copy(a,S(3));if(Sign(Basic(r))<0)BrNat.Neg(a);
                }
                BrNat.Copy(den,S(0));
                // undo (R/C)*(qy/R)*(C/qj); positive decade scales cancel exactly.
                int normalizedStep=q[p]-decade[p]+decade[j]-q[j],originalStep=decade[p]-decade[j]+normalizedStep;
                var nr=BrNarrow(a,den,tmp,originalStep,j,ref b,audit);
                if(!nr.IsOk)return nr.Error;output[j]=nr.Value;
            }
            return MathErrorCode.None;
        }
    }
    private static bool BrFold64(Int128 value,Int128 a,Int128 h,Int128 v,Int128 den,int bits,out Int128 result)
    {
        result=0;if(den<=0||a<=0)return false;
        Int128 numer=value*a-h*v;var (quot,rem)=Int128.DivRem(numer,den);
        Int128 cap=(Int128)1<<bits;
        if(rem!=0||quot<=-cap||quot>=cap)return false;
        result=quot;return true;
    }
    private static bool BrFold128(Int128 value,Int128 a,Int128 h,Int128 v,scoped ReadOnlySpan<uint> den,int bits,
        scoped Span<uint> aa,scoped Span<uint> bb,scoped Span<uint> product,scoped Span<uint> other,scoped Span<uint> tmp,
        ref DslExecutionBudget b,out Int128 result)
    {
        result=0;if(BrNat.Sign(den)<=0||a<=0)return false;
        BrNat.From128(aa,value);BrNat.From128(bb,a);BrNat.Mul(product,aa,bb,ref b);
        BrNat.From128(aa,h);BrNat.From128(bb,v);BrNat.Mul(other,aa,bb,ref b);
        BrNat.Add(product,other,-1,ref b);int sign=BrNat.Sign(product);
        if(BrNat.Bits(product)-BrNat.Bits(den)>bits)return false;
        UInt128 q=BrNat.Quot(product,den,tmp,ref b);
        if(product[0]!=0||q>=((UInt128)1<<bits))return false;
        result=sign<0?-(Int128)q:(Int128)q;return true;
    }
    // Isolated malformed-dictionary assertion through the exact same product
    // operation used for each compact exchange (not an alternate implementation).
    internal static MathErrorCode BrFoldProbe(bool wide,Int128 value,Int128 a,Int128 h,Int128 v,Int128 den,
        ref DslExecutionBudget b,out Int128 result)
    {
        if(!wide)return BrFold64(value,a,h,v,den,62,out result)?MathErrorCode.None:MathErrorCode.ConvergenceFailure;
        Span<uint> scratch=stackalloc uint[42];var d=scratch[..5];BrNat.From128(d,den);
        bool ok=BrFold128(value,a,h,v,d,125,scratch.Slice(5,5),scratch.Slice(10,5),scratch.Slice(15,9),scratch.Slice(24,9),scratch.Slice(33,9),ref b,out result);
        return ok?MathErrorCode.None:MathErrorCode.ConvergenceFailure;
    }
    internal static MathErrorCode BrAdmit(long raw,int positiveKinds,ref DslExecutionBudget b,RobustAudit? obs=null)
        =>!BrPay("exchange",raw,ref b,obs)?MathErrorCode.BudgetExceeded:positiveKinds==0?MathErrorCode.ConvergenceFailure:MathErrorCode.None;
    // Single output gate for already staged signed numerator / positive denominator.
    internal static MathResult<decimal> BrNarrow(scoped Span<uint> a,scoped Span<uint> den,scoped Span<uint> tmp,int exp,int coefficient,
        ref DslExecutionBudget b,RobustAudit? obs=null)
    {
        if(exp>=0)BrNat.ScaleOutput(a,exp,ref b);else BrNat.ScaleOutput(den,-exp,ref b);
        double dv=BrNat.Ratio(a,den,tmp,ref b);obs?.NarrowBits(coefficient,BitConverter.DoubleToUInt64Bits(dv));
        return double.IsFinite(dv)?DslElementaryMath.NarrowDouble(dv):MathResult<decimal>.Fail(MathErrorCode.NonFiniteResult);
    }
}


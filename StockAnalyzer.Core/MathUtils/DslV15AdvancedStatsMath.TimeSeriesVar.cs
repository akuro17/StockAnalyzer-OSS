using System;
using System.Numerics;
using StockAnalyzer.Core.Models;

namespace StockAnalyzer.Core.MathUtils;

internal static partial class DslV15AdvancedStatsMath
{
    // MP3 is deliberately internal. Exact-word scratch is signed magnitude with
    // a length/sign header; every operation works on the active length only.
    private static class TsWords
    {
        internal const int RowWords = 23, EgMinorWords = 383, VarMinorWords = 211, WideWords = 762;
        private static readonly uint[] Primes =
        [
            2147483647u, 2147483629u, 2147483587u, 2147483579u, 2147483563u, 2147483549u, 2147483543u, 2147483497u,
            2147483489u, 2147483477u, 2147483423u, 2147483399u, 2147483353u, 2147483323u, 2147483269u, 2147483249u,
            2147483237u, 2147483179u, 2147483171u, 2147483137u, 2147483123u, 2147483077u, 2147483069u, 2147483059u,
            2147483053u, 2147483033u, 2147483029u, 2147482951u, 2147482949u, 2147482943u, 2147482937u, 2147482921u,
            2147482877u, 2147482873u, 2147482867u, 2147482859u, 2147482819u, 2147482817u, 2147482811u, 2147482801u,
            2147482763u, 2147482739u, 2147482697u, 2147482693u, 2147482681u, 2147482663u, 2147482661u, 2147482621u,
            2147482591u, 2147482583u, 2147482577u, 2147482507u, 2147482501u, 2147482481u, 2147482417u, 2147482409u,
            2147482367u, 2147482361u, 2147482349u, 2147482343u, 2147482327u, 2147482291u, 2147482273u, 2147482237u,
            2147482231u, 2147482223u, 2147482121u, 2147482093u, 2147482091u, 2147482081u, 2147482063u, 2147482021u,
            2147481997u, 2147481967u, 2147481949u, 2147481937u, 2147481907u, 2147481901u, 2147481899u, 2147481893u,
            2147481883u, 2147481863u, 2147481827u, 2147481811u, 2147481797u, 2147481793u, 2147481673u, 2147481629u,
            2147481571u, 2147481563u, 2147481529u, 2147481509u, 2147481499u, 2147481491u, 2147481487u, 2147481373u,
            2147481367u, 2147481359u, 2147481353u, 2147481337u, 2147481317u, 2147481311u, 2147481283u, 2147481269u,
            2147481263u, 2147481247u, 2147481209u, 2147481199u, 2147481179u, 2147481173u, 2147481151u, 2147481143u,
            2147481139u, 2147481071u, 2147481053u, 2147481031u, 2147481019u, 2147480989u, 2147480971u, 2147480969u,
            2147480957u, 2147480941u, 2147480927u, 2147480921u, 2147480899u, 2147480897u, 2147480893u, 2147480849u,
            2147480843u, 2147480837u, 2147480791u, 2147480747u, 2147480743u, 2147480723u, 2147480707u, 2147480683u,
            2147480677u, 2147480651u, 2147480641u, 2147480623u, 2147480611u, 2147480591u, 2147480551u, 2147480527u,
            2147480519u, 2147480507u, 2147480471u, 2147480459u, 2147480437u, 2147480429u, 2147480369u, 2147480327u,
            2147480311u, 2147480299u, 2147480297u, 2147480227u, 2147480219u, 2147480207u, 2147480197u, 2147480161u,
            2147480039u, 2147480011u, 2147480009u, 2147479991u, 2147479937u, 2147479907u, 2147479897u, 2147479891u,
            2147479879u, 2147479823u, 2147479819u, 2147479787u, 2147479781u, 2147479757u, 2147479753u, 2147479751u,
            2147479681u, 2147479657u, 2147479643u, 2147479637u, 2147479619u, 2147479601u, 2147479589u, 2147479573u,
            2147479549u, 2147479547u, 2147479531u, 2147479517u, 2147479513u, 2147479507u, 2147479489u, 2147479447u,
            2147479421u, 2147479403u, 2147479381u, 2147479361u, 2147479349u, 2147479339u, 2147479307u, 2147479273u,
            2147479259u, 2147479231u, 2147479189u, 2147479171u, 2147479133u, 2147479129u, 2147479121u, 2147479097u,
            2147479091u, 2147479079u, 2147479063u, 2147479057u, 2147479031u, 2147479013u, 2147478997u, 2147478967u,
            2147478961u, 2147478959u, 2147478937u, 2147478919u, 2147478911u, 2147478899u, 2147478889u, 2147478863u,
            2147478859u, 2147478821u, 2147478791u, 2147478763u, 2147478733u, 2147478731u, 2147478727u, 2147478721u,
            2147478719u, 2147478703u, 2147478701u, 2147478673u, 2147478661u, 2147478659u, 2147478653u, 2147478649u,
            2147478647u, 2147478611u, 2147478601u, 2147478581u, 2147478569u, 2147478563u, 2147478521u, 2147478517u,
            2147478503u, 2147478497u, 2147478491u, 2147478481u, 2147478461u, 2147478373u, 2147478349u, 2147478331u,
            2147478299u, 2147478293u, 2147478259u, 2147478253u, 2147478149u, 2147478133u, 2147478127u, 2147478089u,
            2147478083u, 2147478079u, 2147478049u, 2147478017u, 2147478013u, 2147477989u, 2147477953u, 2147477933u,
            2147477881u, 2147477879u, 2147477873u, 2147477861u, 2147477851u, 2147477833u, 2147477809u, 2147477807u,
            2147477737u, 2147477701u, 2147477699u, 2147477687u, 2147477681u, 2147477627u, 2147477599u, 2147477533u,
            2147477531u, 2147477513u, 2147477503u, 2147477473u, 2147477467u, 2147477443u, 2147477419u, 2147477399u,
            2147477393u, 2147477323u, 2147477273u, 2147477249u, 2147477237u, 2147477209u, 2147477207u, 2147477203u,
            2147477201u, 2147477191u, 2147477159u, 2147477113u, 2147477107u, 2147477093u, 2147477063u, 2147477029u,
            2147477021u, 2147476979u, 2147476963u, 2147476951u, 2147476943u, 2147476937u, 2147476931u, 2147476927u,
            2147476897u, 2147476871u, 2147476841u, 2147476823u, 2147476819u, 2147476789u, 2147476777u, 2147476769u,
            2147476763u, 2147476741u, 2147476739u, 2147476699u, 2147476693u, 2147476687u, 2147476663u, 2147476649u,
            2147476619u, 2147476607u, 2147476543u, 2147476519u, 2147476517u, 2147476417u, 2147476399u, 2147476381u,
            2147476367u, 2147476327u, 2147476321u, 2147476291u, 2147476249u, 2147476211u, 2147476183u, 2147476169u,
            2147476141u, 2147476139u, 2147476127u, 2147476109u, 2147476087u, 2147476073u, 2147476031u, 2147475997u,
            2147475977u, 2147475973u, 2147475971u, 2147475929u, 2147475899u, 2147475871u, 2147475859u, 2147475851u,
            2147475829u, 2147475797u, 2147475791u, 2147475787u, 2147475739u, 2147475721u, 2147475713u, 2147475691u,
            2147475653u, 2147475641u, 2147475601u, 2147475593u, 2147475587u, 2147475563u, 2147475559u, 2147475553u,
            2147475541u, 2147475521u, 2147475509u, 2147475503u, 2147475497u, 2147475487u, 2147475481u, 2147475439u,
        ];

        internal static int Length(ReadOnlySpan<uint> a) => (int)(a[0] & 0x7fffffffU);
        internal static bool Negative(ReadOnlySpan<uint> a) => (a[0] >> 31) != 0;
        private static void SetHead(Span<uint> a, int n, bool neg)
            => a[0] = (uint)n | (neg && n != 0 ? 0x80000000U : 0U);
        internal static void Small(Span<uint> a, ulong v)
        {
            a[1] = (uint)v; a[2] = (uint)(v >> 32);
            SetHead(a, v == 0 ? 0 : v >> 32 == 0 ? 1 : 2, false);
        }
        private static bool Pay(ref DslExecutionBudget b, long work) => b.TryConsumeOps(checked(work + 13));
        internal static int Bits(ReadOnlySpan<uint> a) =>
            Length(a) == 0 ? 0 : 32 * Length(a) - BitOperations.LeadingZeroCount(a[Length(a)]);
        private static bool Normalize(scoped Span<uint> a, int n, bool neg, ref DslExecutionBudget b)
        {
            if (!Pay(ref b, 3L*n + 2)) return false;
            while (n > 0 && a[n] == 0)
            {
                if ((n & 63) == 0) b.ThrowIfCancellationRequested();
                n--;
            }
            SetHead(a, n, neg);
            return true;
        }
        internal static bool Copy(scoped Span<uint> dest, scoped ReadOnlySpan<uint> src, ref DslExecutionBudget b)
        {
            int n = Length(src) + 1;
            if (!Pay(ref b, n + 2)) return false;
            src[..n].CopyTo(dest);
            return true;
        }
        internal static bool Compare(scoped ReadOnlySpan<uint> a, scoped ReadOnlySpan<uint> c,
            ref DslExecutionBudget b, out int comparison)
        {
            comparison = 0;
            int n = Length(a), h = Length(c);
            if (!Pay(ref b, 4)) return false;
            if (n != h) { comparison = n.CompareTo(h); return true; }
            for (int i = n; i > 0; i--)
            {
                if (!Pay(ref b, 3)) return false;
                if (a[i] != c[i]) { comparison = a[i].CompareTo(c[i]); return true; }
            }
            return true;
        }
        internal static bool Scale(scoped Span<uint> a, uint factor, ref DslExecutionBudget b)
        {
            int n = Length(a);
            if (!Pay(ref b, 12)) return false;
            ulong carry = 0;
            for (int first = 1; first <= n;)
            {
                int end = Math.Min(first + 64, n + 1);
                if (!Pay(ref b, 8L * (end-first) + 10)) return false;
                for (int i = first; i < end; i++)
                {
                    ulong v = (ulong)a[i]*factor + carry;
                    a[i] = (uint)v; carry = v >> 32;
                }
                first = end;
            }
            if (carry != 0) a[++n] = (uint)carry;
            if (factor == 0) n = 0;
            SetHead(a, n, Negative(a));
            return true;
        }
        internal static bool Add(scoped Span<uint> a, scoped ReadOnlySpan<uint> c, bool subtract, ref DslExecutionBudget b)
        {
            int n = Length(a), h = Length(c);
            if (!Pay(ref b, 9)) return false;
            if (h == 0) return true;
            bool sa = Negative(a), sc = Negative(c) ^ subtract;
            if (n == 0)
            {
                if (!Copy(a,c,ref b)) return false;
                SetHead(a,h,sc); return true;
            }
            int k = Math.Max(n,h);
            if (sa == sc)
            {
                if (!Pay(ref b, 10L*k + 7)) return false;
                ulong carry = 0;
                for(int i=1;i<=k;i++)
                {
                    if ((i&63)==0)b.ThrowIfCancellationRequested();
                    ulong v = carry + (i<=n?a[i]:0) + (i<=h?c[i]:0);
                    a[i]=(uint)v;carry=v>>32;
                }
                if(carry!=0)a[++k]=(uint)carry;
                SetHead(a,k,sa);return true;
            }
            if(!Compare(a,c,ref b,out int cmp))return false;
            if(cmp==0){a[0]=0;return true;}
            if(!Pay(ref b,13L*k+6))return false;
            ulong borrow=0;
            for(int i=1;i<=k;i++)
            {
                if((i&63)==0)b.ThrowIfCancellationRequested();
                uint left=i<=n?a[i]:0,right=i<=h?c[i]:0;
                if(cmp<0)(left,right)=(right,left);
                ulong tail=(ulong)right+borrow;
                a[i]=unchecked(left-(uint)tail);borrow=(ulong)left<tail?1u:0u;
            }
            return Normalize(a,k,cmp>0?sa:sc,ref b);
        }
        internal static bool Multiply(scoped Span<uint> o,scoped ReadOnlySpan<uint> a,scoped ReadOnlySpan<uint> c,
            ref DslExecutionBudget b)
        {
            int n=Length(a),h=Length(c);
            if(!Pay(ref b,8))return false;
            if(n==0||h==0){o[0]=0;return true;}
            int sz=n+h;
            if(!Pay(ref b,sz+2))return false;
            o.Slice(1,sz).Clear();
            for(int i=1;i<=n;i++)
            {
                if(!Pay(ref b,11L*h+7))return false;
                ulong carry=0;uint f=a[i];
                for(int j=1;j<=h;j++)
                {
                    if((j&63)==0)b.ThrowIfCancellationRequested();
                    ulong v=(ulong)f*c[j]+o[i+j-1]+carry;
                    o[i+j-1]=(uint)v;carry=v>>32;
                }
                o[i+h]=(uint)carry;
            }
            return Normalize(o,sz,Negative(a)^Negative(c),ref b);
        }
        internal static int ScaleOf(decimal d,Span<int> bits)
        {
            decimal.GetBits(d,bits);
            return (bits[3]>>16)&255;
        }
        internal static bool Load(decimal d,int s,scoped Span<uint> a,scoped Span<int> bits,ref DslExecutionBudget b)
        {
            if(!Pay(ref b,18))return false;
            int e=ScaleOf(d,bits);
            a[1]=(uint)bits[0];a[2]=(uint)bits[1];a[3]=(uint)bits[2];
            if(!Normalize(a,3,bits[3]<0,ref b))return false;
            while(e+9<=s)
            {
                if(!Pay(ref b,4)||!Scale(a,1000000000,ref b))return false;
                e+=9;
            }
            while(e<s)
            {
                if(!Pay(ref b,3)||!Scale(a,10,ref b))return false;
                e++;
            }
            return true;
        }
        internal static bool Scale10(scoped Span<uint> a,int e,ref DslExecutionBudget b)
        {
            while(e>=9)
            {
                if(!Pay(ref b,3)||!Scale(a,1000000000,ref b))return false;
                e-=9;
            }
            if(e==0)return true;
            if(!Pay(ref b,3L*e+5))return false;
            uint d=1;for(int i=0;i<e;i++)d*=10;
            return Scale(a,d,ref b);
        }
        private static bool RemSmall(scoped ReadOnlySpan<uint> a,uint d,ref DslExecutionBudget b,out uint rem)
        {
            rem=0;int n=Length(a);
            if(!Pay(ref b,6L*n+4))return false;
            ulong r=0;
            for(int i=n;i>0;i--)r=((r<<32)+a[i])%d;
            rem=(uint)r;return true;
        }
        private static bool DivideSmall(scoped Span<uint> a,uint d,ref DslExecutionBudget b)
        {
            int n=Length(a);bool sign=Negative(a);
            if(!Pay(ref b,9L*n+7))return false;
            ulong r=0;
            for(int i=n;i>0;i--){ulong v=(r<<32)+a[i];a[i]=(uint)(v/d);r=v%d;}
            return Normalize(a,n,sign,ref b);
        }
        internal static bool CommonDecimalPower(scoped ReadOnlySpan<uint> a,int ceiling,scoped Span<uint> temp,
            ref DslExecutionBudget b,out int power)
        {
            power=0;
            if(!Pay(ref b,7))return false;
            if(Length(a)==0){power=ceiling;return true;}
            if(!Copy(temp,a,ref b))return false;
            while(ceiling-power>=9)
            {
                if(!Pay(ref b,6)||!RemSmall(temp,1000000000,ref b,out uint r))return false;
                if(r!=0)break;
                if(!DivideSmall(temp,1000000000,ref b))return false;
                power+=9;
            }
            while(power<ceiling)
            {
                if(!Pay(ref b,5)||!RemSmall(temp,10,ref b,out uint r))return false;
                if(r!=0)break;
                if(!DivideSmall(temp,10,ref b))return false;
                power++;
            }
            return true;
        }
        internal static bool Reduce(scoped Span<uint> a,int k,ref DslExecutionBudget b)
        {
            while(k>=9)
            {
                if(!Pay(ref b,3)||!DivideSmall(a,1000000000,ref b))return false;
                k-=9;
            }
            if(k==0)return true;
            if(!Pay(ref b,3L*k+5))return false;
            uint d=1;for(int i=0;i<k;i++)d*=10;
            return DivideSmall(a,d,ref b);
        }
        internal static int Slot(int i,int j,int stride)
        {
            if(i<j)(i,j)=(j,i);
            return (i*(i+1)/2+j)*stride;
        }
        internal static bool Accumulate(scoped Span<uint> g,int stride,scoped ReadOnlySpan<uint> row,int sw,int n,
            scoped Span<uint> tmp,ref DslExecutionBudget b)
        {
            for(int i=0;i<n;i++)
                for(int j=0;j<=i;j++)
                    if(!Pay(ref b,7)||!Multiply(tmp,row.Slice(i*sw,sw),row.Slice(j*sw,sw),ref b)
                        ||!Add(g.Slice(Slot(i,j,stride),stride),tmp,false,ref b))return false;
            return true;
        }
        internal static bool CrossCompare(scoped ReadOnlySpan<uint> a,scoped ReadOnlySpan<uint> b0,
            scoped ReadOnlySpan<uint> c,scoped ReadOnlySpan<uint> d,int decimalPower,scoped Span<uint> left,
            scoped Span<uint> right,ref DslExecutionBudget b,out int cmp)
        {
            cmp=0;
            return Pay(ref b,10)&&Multiply(left,a,b0,ref b)&&Multiply(right,c,d,ref b)
                &&Scale10(left,decimalPower,ref b)&&Compare(left,right,ref b,out cmp);
        }


        private static bool Remainder(scoped ReadOnlySpan<uint> a,int n,uint p,ref DslExecutionBudget b,out uint r)
        {
            r=0;
            if(!Pay(ref b,8L*n+3))return false;
            ulong v=0;
            for(int k=n-1;k>=0;k--)
            {
                if((k&63)==0)b.ThrowIfCancellationRequested();
                v=((v<<32)|a[k])%p;
            }
            r=(uint)v;return true;
        }
        private static bool Inverse(uint a,uint p,ref DslExecutionBudget b,out uint value)
        {
            value=1;uint n=p-2;
            if(!Pay(ref b,7L*31+4L*BitOperations.PopCount(n)+4))return false;
            while(n>0)
            {
                if((n&1)!=0)value=(uint)((ulong)value*a%p);
                n>>=1;if(n!=0)a=(uint)((ulong)a*a%p);
            }
            return true;
        }
        private static bool ModDet(scoped Span<uint> mat,int n,uint p,ref DslExecutionBudget b,out uint value)
        {
            value=1;bool neg=false;
            for(int k=0;k<n;k++)
            {
                if(!Pay(ref b,5))return false;
                int row=k;
                while(row<n&&mat[row*n+k]==0)
                {
                    if(!Pay(ref b,6))return false;
                    row++;
                }
                if(row==n){value=0;return true;}
                if(row!=k)
                {
                    if(!Pay(ref b,5L*(n-k)+3))return false;
                    for(int j=k;j<n;j++)(mat[k*n+j],mat[row*n+j])=(mat[row*n+j],mat[k*n+j]);
                    neg=!neg;
                }
                uint piv=mat[k*n+k];
                if(!Pay(ref b,5))return false;
                value=(uint)((ulong)value*piv%p);
                if(k+1==n)continue;
                if(!Inverse(piv,p,ref b,out uint inv))return false;
                for(int i=k+1;i<n;i++)
                {
                    if(!Pay(ref b,5))return false;
                    uint col=mat[i*n+k];if(col==0)continue;
                    uint f=(uint)((ulong)col*inv%p);
                    if(!Pay(ref b,11L*(n-k-1)+5))return false;
                    for(int j=k+1;j<n;j++)
                    {
                        uint q=(uint)((ulong)f*mat[k*n+j]%p),v=mat[i*n+j];
                        mat[i*n+j]=v>=q?v-q:p-(q-v);
                    }
                }
            }
            if(!Pay(ref b,5))return false;
            value=neg&&value!=0?p-value:value;return true;
        }
        private static bool Effective(scoped ReadOnlySpan<uint> a,ref DslExecutionBudget b,out int n)
        {
            n=a.Length;
            if(!Pay(ref b,3L*n+3))return false;
            while(n!=0&&a[n-1]==0)
            {
                if((n&63)==0)b.ThrowIfCancellationRequested();
                n--;
            }
            return true;
        }
        private static int BitLength(ReadOnlySpan<uint> a,int len)
            => len==0?0:(len-1)*32+32-BitOperations.LeadingZeroCount(a[len-1]);
        private static bool MultiAdd(scoped Span<uint> dst,scoped ReadOnlySpan<uint> m,int n,uint a,
            ref DslExecutionBudget b,out int len)
        {
            len=0;
            if(!Pay(ref b,12L*n+8))return false;
            ulong carry=0;
            for(int i=0;i<n;i++)
            {
                if((i&63)==0)b.ThrowIfCancellationRequested();
                ulong v=(ulong)m[i]*a+dst[i]+carry;
                dst[i]=(uint)v;carry=v>>32;
            }
            dst[n]=(uint)carry;len=carry==0?n:n+1;return true;
        }
        private static bool Multi(scoped Span<uint> m,int n,uint p,ref DslExecutionBudget b,out int len)
        {
            len=0;
            if(!Pay(ref b,9L*n+8))return false;
            ulong c=0;
            for(int i=0;i<n;i++)
            {
                if((i&63)==0)b.ThrowIfCancellationRequested();
                ulong h=(ulong)m[i]*p+c;m[i]=(uint)h;c=h>>32;
            }
            m[n]=(uint)c;len=c==0?n:n+1;return true;
        }
        private static bool Subtract(scoped ReadOnlySpan<uint> a,scoped ReadOnlySpan<uint> c,
            scoped Span<uint> dst,int len,ref DslExecutionBudget b,out int n)
        {
            n=0;if(!Pay(ref b,12L*len+3))return false;
            ulong borrow=0;
            for(int i=0;i<len;i++)
            {
                if((i&63)==0)b.ThrowIfCancellationRequested();
                ulong q=(ulong)c[i]+borrow;uint v=a[i];
                dst[i]=unchecked(v-(uint)q);borrow=(ulong)v<q?1u:0u;
            }
            return Effective(dst[..len],ref b,out n);
        }
        private static bool CompareRaw(scoped ReadOnlySpan<uint> a,int na,scoped ReadOnlySpan<uint> c,int nc,
            ref DslExecutionBudget b,out int cmp)
        {
            cmp=0;if(!Pay(ref b,4))return false;
            if(na!=nc){cmp=na.CompareTo(nc);return true;}
            for(int i=na-1;i>=0;i--)
            {
                if(!Pay(ref b,3))return false;
                if(a[i]!=c[i]){cmp=a[i].CompareTo(c[i]);return true;}
            }
            return true;
        }
        // CRT's centered representative is unique only when modulus > 2*Hadamard bound.
        internal static bool Minor(scoped ReadOnlySpan<uint> gram,int stride,scoped ReadOnlySpan<int> rows,
            scoped ReadOnlySpan<int> cols,scoped Span<uint> dst,scoped Span<uint> work,ref DslExecutionBudget b)
        {
            int r=rows.Length,sum=0;
            if(r==0){if(!Pay(ref b,4))return false;Small(dst,1);return true;}
            if(!Pay(ref b,14L*r+3))return false;
            for(int k=0;k<r;k++)
            {
                int i=Slot(rows[k],rows[k],stride),j=Slot(cols[k],cols[k],stride);
                int a=Bits(gram.Slice(i,stride)),c=Bits(gram.Slice(j,stride));
                if(a==0||c==0){SetHead(dst,0,false);return true;}
                sum+=a+c;
            }
            int bound=(sum+1)/2,cap=(bound+65)/32+1;
            var m=work[..cap];var x=work.Slice(cap,cap);var diff=work.Slice(2*cap,cap);var mat=work.Slice(3*cap,r*r);
            if(!Pay(ref b,2L*cap+8))return false;
            m.Clear();x.Clear();m[0]=1;int ml=1,xl=0;
            foreach(uint p in Primes)
            {
                if(!Pay(ref b,5))return false;
                for(int i=0;i<r;i++)
                    for(int j=0;j<r;j++)
                    {
                        if(!Pay(ref b,7))return false;
                        int at=Slot(rows[i],cols[j],stride);
                        var cell=gram.Slice(at,stride);
                        if(!Remainder(cell[1..],Length(cell),p,ref b,out uint q))return false;
                        mat[i*r+j]=Negative(cell)&&q!=0?p-q:q;
                    }
                if(!ModDet(mat,r,p,ref b,out uint d)||!Remainder(x,xl,p,ref b,out uint xm)
                    ||!Remainder(m,ml,p,ref b,out uint mm)||!Pay(ref b,9)
                    ||!Inverse(mm,p,ref b,out uint inv))return false;
                uint delta=d>=xm?d-xm:p-(xm-d),t=(uint)((ulong)delta*inv%p);
                if(!MultiAdd(x,m,ml,t,ref b,out xl)||!Effective(x[..xl],ref b,out xl)
                    ||!Multi(m,ml,p,ref b,out ml))return false;
                if(BitLength(m,ml)<bound+2)continue;
                if(!Subtract(m,x,diff,ml,ref b,out int dn)||!CompareRaw(x,xl,diff,dn,ref b,out int cmp))return false;
                int n=cmp>0?dn:xl;
                if(!Pay(ref b,n+8))return false;
                (cmp>0?diff:x)[..n].CopyTo(dst[1..]);SetHead(dst,n,cmp>0);return true;
            }
            // The legal shape/Hadamard bound is smaller than the fixed table's modulus.
            throw new InvalidOperationException("MP3 determinant bound invariant");
        }

        private static uint ShiftWord(scoped ReadOnlySpan<uint> a,int len,int i,int shift)
        {
            int k=i-(shift>>5),r=shift&31;
            uint hi=(uint)k<(uint)len?a[k]:0;
            if(r==0)return hi;
            uint lo=(uint)(k-1)<(uint)len?a[k-1]:0;
            return (hi<<r)|(lo>>(32-r));
        }
        private static bool CompareShift(scoped ReadOnlySpan<uint> a,scoped ReadOnlySpan<uint> c,
            int exponent,ref DslExecutionBudget b,out int cmp)
        {
            cmp=0;if(!Pay(ref b,18))return false;
            if(a.Length==0||c.Length==0){cmp=a.Length.CompareTo(c.Length);return true;}
            int x=BitLength(a,a.Length),y=BitLength(c,c.Length)+exponent;
            if(x!=y){cmp=x.CompareTo(y);return true;}
            int sa=exponent<0?-exponent:0,sc=exponent>0?exponent:0;
            for(int i=(x+sa-1)>>5;i>=0;i--)
            {
                if(!Pay(ref b,25))return false;
                uint u=ShiftWord(a,a.Length,i,sa),v=ShiftWord(c,c.Length,i,sc);
                if(u!=v){cmp=u.CompareTo(v);return true;}
            }
            return true;
        }
        internal static bool CompareDyadic(scoped ReadOnlySpan<uint> num,scoped ReadOnlySpan<uint> den,
            ulong mant,int exp,bool squared,scoped Span<uint> work,ref DslExecutionBudget b,out int cmp)
        {
            cmp=0;if(!Pay(ref b,13))return false;
            if(mant==0){cmp=num.Length==0?0:1;return true;}
            UInt128 v=squared?(UInt128)mant*mant:(UInt128)mant;int e=squared?2*exp:exp;
            int fl=0;UInt128 a=v;while(a!=0){fl++;a>>=32;}
            int size=den.Length+fl;
            if(!Pay(ref b,7L*fl+size+4))return false;
            work=work[..size];work.Clear();
            for(int j=0;j<fl;j++)
            {
                uint f=(uint)v;v>>=32;
                if(!Pay(ref b,10L*den.Length+9))return false;
                ulong carry=0;
                for(int i=0;i<den.Length;i++)
                {
                    if((i&63)==0)b.ThrowIfCancellationRequested();
                    ulong t=(ulong)den[i]*f+work[i+j]+carry;work[i+j]=(uint)t;carry=t>>32;
                }
                work[j+den.Length]=(uint)carry;
            }
            int len=size;
            while(len>0&&work[len-1]==0){if(!Pay(ref b,3))return false;len--;}
            return CompareShift(num,work[..len],e,ref b,out cmp);
        }
        internal static void Decode(ulong b,out ulong m,out int e)
        {
            e=(int)(b>>52);m=b&0xfffffffffffffUL;
            if(e==0)e=-1074;else{m|=1UL<<52;e-=1075;}
        }
        internal static bool Project(scoped ReadOnlySpan<uint> n,scoped ReadOnlySpan<uint> d,bool root,bool negative,
            scoped Span<uint> work,ref DslExecutionBudget b,out double raw)
        {
            raw=0;
            ulong lo=0,hi=BitConverter.DoubleToUInt64Bits(IndicatorDefaultConstants.MaxDoubleToDecimalMagnitude)+1;
            n=n.Slice(1,Length(n));d=d.Slice(1,Length(d));
            while(true)
            {
                if(!Pay(ref b,18))return false;
                if(lo+1>=hi)break;
                ulong x=lo+(hi-lo)/2;Decode(x,out ulong m,out int e);
                if(!CompareDyadic(n,d,m,e,root,work,ref b,out int cmp))return false;
                if(cmp>=0)lo=x;else hi=x;
            }
            if(!Pay(ref b,23))return false;
            Decode(lo,out ulong a,out int ea);Decode(hi,out ulong h,out int eh);
            int min=Math.Min(ea,eh);ulong rm=(a<<(ea-min))+(h<<(eh-min));
            if(!CompareDyadic(n,d,rm,min-1,root,work,ref b,out int c))return false;
            raw=BitConverter.UInt64BitsToDouble(c<0||c==0&&(lo&1)==0?lo:hi);
            if(negative)raw=-raw;
            return true;
        }


        private static bool RationalCutoff(int m,int j,ref DslExecutionBudget b,out uint factor)
        {
            int x=m;factor=1;
            for(int p=2;;p++)
            {
                if(!Pay(ref b,7))return false;
                if(p*p>x)break;
                int e=0;
                while(x%p==0)
                {
                    if(!Pay(ref b,7))return false;
                    x/=p;e++;
                }
                if(e==0)continue;
                if(!Pay(ref b,7))return false;
                if(j*e%m!=0){factor=0;return true;}
                for(int k=j*e/m;k>0;k--){if(!Pay(ref b,5))return false;factor*=(uint)p;}
            }
            if(x>1)
            {
                if(!Pay(ref b,7))return false;
                if(j%m!=0){factor=0;return true;}
                for(int k=j/m;k>0;k--){if(!Pay(ref b,4))return false;factor*=(uint)x;}
            }
            return true;
        }
        private struct BoundSlot
        {
            public int Off, Exponent;
            public BoundSlot(int off){Off=off;Exponent=0;}
        }
        private static bool Trim(scoped Span<uint> o,scoped ReadOnlySpan<uint> a,int shift,bool up,ref DslExecutionBudget b)
        {
            int n=Length(a),ws=shift>>5,rs=shift&31,q=Math.Max(0,n-ws);bool lost=false;
            if(!Pay(ref b,6+3L*Math.Min(n,ws)))return false;
            for(int i=1;i<=Math.Min(n,ws);i++){if((i&63)==0)b.ThrowIfCancellationRequested();lost|=a[i]!=0;}
            if(rs!=0&&ws<n)lost|=(a[ws+1]&((1u<<rs)-1))!=0;
            if(!Pay(ref b,8L*q+9))return false;
            for(int j=1;j<=q;j++)
            {
                if((j&63)==0)b.ThrowIfCancellationRequested();
                int k=j+ws;o[j]=rs==0?a[k]:(a[k]>>rs)|(k<n?a[k+1]<<(32-rs):0);
            }
            while(q>0&&o[q]==0){if((q&63)==0)b.ThrowIfCancellationRequested();q--;}
            if(up&&lost)
            {
                uint carry=1;int j=1;
                while(j<=q&&carry!=0)
                {
                    if(!Pay(ref b,6))return false;
                    o[j]++;carry=o[j++]==0?1u:0u;
                }
                if(carry!=0)o[++q]=1;
            }
            SetHead(o,q,false);return true;
        }
        private static bool BoundInit(scoped Span<uint> ws,int w,ref BoundSlot p,scoped ReadOnlySpan<uint> a,
            int bits,ref DslExecutionBudget b)
        {
            int shift=Math.Max(0,Bits(a)-bits);
            if(!Trim(ws.Slice(p.Off*w,w),a,shift,false,ref b)||!Trim(ws.Slice((p.Off+1)*w,w),a,shift,true,ref b))return false;
            p.Exponent=shift;return true;
        }
        private static bool BoundProduct(scoped Span<uint> ws,int w,BoundSlot a,BoundSlot c,ref BoundSlot dest,int bits,
            scoped Span<uint> work,ref DslExecutionBudget b)
        {
            int t=2*w+2;var lo=work[..t];var hi=work.Slice(t,t);
            if(!Multiply(lo,ws.Slice(a.Off*w,w),ws.Slice(c.Off*w,w),ref b)
                ||!Multiply(hi,ws.Slice((a.Off+1)*w,w),ws.Slice((c.Off+1)*w,w),ref b)
                ||!Pay(ref b,14))return false;
            int shift=Math.Max(0,Bits(hi)-bits);
            if(!Trim(ws.Slice(dest.Off*w,w),lo,shift,false,ref b)
                ||!Trim(ws.Slice((dest.Off+1)*w,w),hi,shift,true,ref b))return false;
            dest.Exponent=checked(a.Exponent+c.Exponent+shift);return true;
        }
        private static bool BoundPower(scoped Span<uint> ws,int w,ref BoundSlot dest,scoped ReadOnlySpan<uint> a,
            int exp,int bits,scoped Span<uint> tmp,ref DslExecutionBudget b)
        {
            var x=new BoundSlot(6);
            if(!BoundInit(ws,w,ref x,a,bits,ref b)||!Pay(ref b,12))return false;
            Small(ws.Slice(dest.Off*w,w),1);Small(ws.Slice((dest.Off+1)*w,w),1);dest.Exponent=0;
            while(exp!=0)
            {
                if(!Pay(ref b,10))return false;
                if((exp&1)!=0&&!BoundProduct(ws,w,dest,x,ref dest,bits,tmp,ref b))return false;
                exp>>=1;
                if(exp!=0&&!BoundProduct(ws,w,x,x,ref x,bits,tmp,ref b))return false;
            }
            return true;
        }
        private static bool CompareBounds(scoped ReadOnlySpan<uint> a,BoundSlot sa,scoped ReadOnlySpan<uint> c,BoundSlot sc,
            ref DslExecutionBudget b,out int cmp)
            => CompareShift(a.Slice(1,Length(a)),c.Slice(1,Length(c)),sc.Exponent-sa.Exponent,ref b,out cmp);
        private static bool FastBic(scoped ReadOnlySpan<uint> a,scoped ReadOnlySpan<uint> c,int m,int j,int lastBits,
            ref DslExecutionBudget b,out int sign)
        {
            sign=0;int wmax=lastBits/32+3,size=12*wmax+4;
            if(!Pay(ref b,16))return false;
            uint[] rent=TsRent<uint>(size);
            try
            {
                Span<uint> mv=stackalloc uint[3];Small(mv,(uint)m);
                for(int bits=32;bits<=lastBits;bits*=2)
                {
                    if(!Pay(ref b,12))return false;
                    int w=bits/32+3;var ws=rent.AsSpan(0,8*w);var tmp=rent.AsSpan(8*w,4*w+4);
                    var left=new BoundSlot(0);var fac=new BoundSlot(2);var right=new BoundSlot(4);
                    if(!BoundPower(ws,w,ref left,a,m,bits,tmp,ref b)
                        ||!BoundPower(ws,w,ref fac,mv,j,bits,tmp,ref b)
                        ||!BoundProduct(ws,w,left,fac,ref left,bits,tmp,ref b)
                        ||!BoundPower(ws,w,ref right,c,m,bits,tmp,ref b))return false;
                    if(!CompareBounds(ws.Slice((left.Off+1)*w,w),left,ws.Slice(right.Off*w,w),right,ref b,out int cmp))return false;
                    if(cmp<0){sign=-1;return true;}
                    if(!CompareBounds(ws.Slice((right.Off+1)*w,w),right,ws.Slice(left.Off*w,w),left,ref b,out cmp))return false;
                    if(cmp<0){sign=1;return true;}
                }
                return true;
            }
            finally{TsReturn<uint>(rent,size);}
        }

        // Logarithmic-depth repeated-squaring DAG. A demand-driven base-2^16
        // product digit recomputes only its valid convolution terms and carry.
        private struct DigitNode{public int L,R,Width,Offset;}
        private struct DigitFrame{public int Node,K,J,I,End,Phase;public ulong Acc,Save;}
        private static bool Digit(scoped Span<DigitNode> g,scoped Span<DigitFrame> frames,scoped ReadOnlySpan<uint> leaves,
            int root,int k,ref DslExecutionBudget b,out ushort value)
        {
            value=0;int top=0;frames[0]=new(){Node=root,K=k};
            for(;;)
            {
                if(!Pay(ref b,10))return false;
                ref DigitFrame f=ref frames[top];ref DigitNode n=ref g[f.Node];
                switch(f.Phase)
                {
                    case 0:
                        if(f.K>=n.Width||n.L<0)
                        {
                            if(!Pay(ref b,16))return false;
                            value=f.K>=n.Width?(ushort)0:(ushort)(leaves[n.Offset+(f.K>>1)]>>((f.K&1)*16));
                            if(top==0)return true;top--;continue;
                        }
                        f.Phase=1;f.J=0;f.Acc=0;continue;
                    case 1:
                        if(!Pay(ref b,18))return false;
                        f.I=Math.Max(0,f.J+1-g[n.R].Width);f.End=Math.Min(f.J,g[n.L].Width-1);f.Phase=2;continue;
                    case 2:
                        if(f.I<=f.End)
                        {
                            if(!Pay(ref b,14))return false;
                            f.Phase=3;int node=n.L,kk=f.I;frames[++top]=new(){Node=node,K=kk};continue;
                        }
                        if(!Pay(ref b,14))return false;
                        value=(ushort)f.Acc;f.Acc>>=16;
                        if(f.J==f.K){if(top==0)return true;top--;continue;}
                        f.J++;f.Phase=1;continue;
                    case 3:
                        if(!Pay(ref b,13))return false;
                        f.Save=value;f.Phase=4;int r=n.R,rk=f.J-f.I;frames[++top]=new(){Node=r,K=rk};continue;
                    default:
                        if(!Pay(ref b,14))return false;
                        f.Acc+=f.Save*value;f.I++;f.Phase=2;continue;
                }
            }
        }
        private static bool Leaf(scoped Span<DigitNode> g,ref int used,scoped ReadOnlySpan<uint> v,int off,
            ref DslExecutionBudget b,out int id)
        {
            id=0;if(!Pay(ref b,18))return false;
            int bits=BitLength(v,v.Length);id=used++;
            g[id]=new(){L=-1,R=-1,Offset=off,Width=(bits+15)/16};return true;
        }
        private static bool NodeProduct(scoped Span<DigitNode> g,ref int used,int i,int j,ref DslExecutionBudget b,out int id)
        {
            id=0;if(!Pay(ref b,14))return false;
            id=used++;g[id]=new(){L=i,R=j,Width=g[i].Width+g[j].Width};return true;
        }
        private static bool NodePower(scoped Span<DigitNode> g,ref int used,int i,int exp,ref DslExecutionBudget b,out int root)
        {
            root=i;
            for(int k=BitOperations.Log2((uint)exp)-1;k>=0;k--)
            {
                if(!Pay(ref b,13)||!NodeProduct(g,ref used,root,root,ref b,out root))return false;
                if(((exp>>k)&1)!=0&&!NodeProduct(g,ref used,root,i,ref b,out root))return false;
            }
            return true;
        }
        private static bool DigitsBic(scoped ReadOnlySpan<uint> a,scoped ReadOnlySpan<uint> c,int m,int j,
            ref DslExecutionBudget b,out int sign)
        {
            sign=0;
            a=a.Slice(1,Length(a));c=c.Slice(1,Length(c));int sz=a.Length+c.Length+1;
            if(!Pay(ref b,sz+6))return false;
            uint[] rent=TsRent<uint>(sz);
            try
            {
                Span<DigitNode> g=stackalloc DigitNode[46];Span<DigitFrame> frames=stackalloc DigitFrame[20];
                a.CopyTo(rent);b.ThrowIfCancellationRequested();c.CopyTo(rent.AsSpan(a.Length));rent[sz-1]=(uint)m;
                int used=0;
                if(!Leaf(g,ref used,a,0,ref b,out int aa)||!Leaf(g,ref used,c,a.Length,ref b,out int cc)
                    ||!Leaf(g,ref used,rent.AsSpan(sz-1,1),sz-1,ref b,out int mm)
                    ||!NodePower(g,ref used,aa,m,ref b,out int ap)||!NodePower(g,ref used,cc,m,ref b,out int cp)
                    ||!NodePower(g,ref used,mm,j,ref b,out int mp)||!NodeProduct(g,ref used,ap,mp,ref b,out int left))return false;
                int max=Math.Max(g[left].Width,g[cp].Width);
                for(int k=max-1;k>=0;k--)
                {
                    if(!Pay(ref b,14)||!Digit(g,frames,rent,left,k,ref b,out ushort x)
                        ||!Digit(g,frames,rent,cp,k,ref b,out ushort y)||!Pay(ref b,12))return false;
                    if(x!=y){sign=x>y?1:-1;return true;}
                }
                return true;
            }
            finally{TsReturn<uint>(rent,sz);}
        }
        internal static bool Bic(scoped Span<uint> a,scoped Span<uint> c,int m,int j,ref DslExecutionBudget b,out int sign,out bool usedDigits,int lastBits=8192)
        {
            sign=0;usedDigits=false;
            if(!RationalCutoff(m,j,ref b,out uint factor))return false;
            if(factor!=0)return Scale(a,factor,ref b)&&Compare(a,c,ref b,out sign);
            if(!FastBic(a,c,m,j,lastBits,ref b,out sign))return false;
            if(sign!=0)return true;usedDigits=true;return DigitsBic(a,c,m,j,ref b,out sign);
        }
    }


    private readonly struct TsInterval
    {
        internal readonly double Lo,Hi;
        internal TsInterval(double x){Lo=x;Hi=x;}
        internal TsInterval(double lo,double hi){Lo=lo;Hi=hi;}
        internal bool Valid=>double.IsFinite(Lo)&&double.IsFinite(Hi)&&Lo<=Hi;
        internal bool Positive=>Valid&&Lo>0;
        internal static TsInterval Invalid=>new(double.NaN);
        private static TsInterval Outward(double a,double b)=>new(Math.BitDecrement(a),Math.BitIncrement(b));
        public static TsInterval operator +(TsInterval a,TsInterval b)=>Outward(a.Lo+b.Lo,a.Hi+b.Hi);
        public static TsInterval operator -(TsInterval a,TsInterval b)=>Outward(a.Lo-b.Hi,a.Hi-b.Lo);
        public static TsInterval operator *(TsInterval a,TsInterval b)
        {
            double x=a.Lo*b.Lo,y=a.Lo*b.Hi,z=a.Hi*b.Lo,w=a.Hi*b.Hi;
            return Outward(Math.Min(Math.Min(x,y),Math.Min(z,w)),Math.Max(Math.Max(x,y),Math.Max(z,w)));
        }
        public static TsInterval operator /(TsInterval a,TsInterval b)
            => b.Lo<=0&&b.Hi>=0?Invalid:a*Outward(1/b.Hi,1/b.Lo);
        internal static TsInterval Root(TsInterval a)
        {
            if(!a.Positive)return Invalid;
            double x=Math.BitDecrement(Math.Sqrt(a.Lo)),y=Math.BitIncrement(Math.Sqrt(a.Hi));
            return Math.BitIncrement(x*x)<=a.Lo&&Math.BitDecrement(y*y)>=a.Hi?new(x,y):Invalid;
        }
        internal static TsInterval Pow(TsInterval a,int n)
        {
            TsInterval t=new(1);while(n>0){if((n&1)!=0)t=t*a;n>>=1;if(n!=0)a=a*a;}return t;
        }
        internal double Middle=>Lo+(Hi-Lo)*0.5;
    }

    private static bool TsDecimalInterval(decimal value,ref DslExecutionBudget budget,out TsInterval result)
    {
        result=TsInterval.Invalid;
        Span<int> bits=stackalloc int[4];Span<uint> num=stackalloc uint[3],den=stackalloc uint[3],work=stackalloc uint[7];
        if(!budget.TryConsumeOps(36))return false;
        decimal.GetBits(value,bits);
        for(int i=0;i<3;i++)num[i]=(uint)bits[i];
        int nl=3;while(nl>0&&num[nl-1]==0)nl--;
        if(nl==0){result=new(0);return true;}
        UInt128 ten=1;int scale=(bits[3]>>16)&255;
        if(!budget.TryConsumeOps(3L*scale+21))return false;
        for(int i=0;i<scale;i++)ten*=10;
        int dl=0;while(ten!=0){den[dl++]=(uint)ten;ten>>=32;}
        double f=Math.Abs((double)value);ulong at=BitConverter.DoubleToUInt64Bits(f);double lo=f,hi=f;
        TsWords.Decode(at,out ulong mant,out int exp);
        if(!TsWords.CompareDyadic(num[..nl],den[..dl],mant,exp,false,work,ref budget,out int cmp))return false;
        if(cmp!=0)
        {
            if(!budget.TryConsumeOps(16))return false;
            ulong adj=cmp>0?at+1:at-1;TsWords.Decode(adj,out mant,out exp);
            if(!TsWords.CompareDyadic(num[..nl],den[..dl],mant,exp,false,work,ref budget,out int q))return false;
            if(q==0)lo=hi=BitConverter.UInt64BitsToDouble(adj);
            else if(cmp!=q){lo=Math.Min(f,BitConverter.UInt64BitsToDouble(adj));hi=Math.Max(f,BitConverter.UInt64BitsToDouble(adj));}
            else
            {
                ulong a=0,c=BitConverter.DoubleToUInt64Bits(Math.ScaleB(1.0,96));
                while(a+1<c)
                {
                    if(!budget.TryConsumeOps(14))return false;
                    ulong v=a+(c-a)/2;TsWords.Decode(v,out mant,out exp);
                    if(!TsWords.CompareDyadic(num[..nl],den[..dl],mant,exp,false,work,ref budget,out int s))return false;
                    if(s==0){a=c=v;break;}if(s>0)a=v;else c=v;
                }
                lo=BitConverter.UInt64BitsToDouble(a);hi=BitConverter.UInt64BitsToDouble(c);
            }
        }
        if(!budget.TryConsumeOps(12))return false;
        result=bits[3]<0?new(-hi,-lo):new(lo,hi);return true;
    }

    // Exact top 53 bits enclose a nonnegative integer without converting the
    // full integer; the lower discarded bits can only move it upward.
    private static bool TsMagnitude(scoped ReadOnlySpan<uint> a,int scale,ref DslExecutionBudget b,out TsInterval res)
    {
        res=new(0);int bits=TsWords.Bits(a);
        if(!b.TryConsumeOps(12))return false;
        if(bits==0)return true;
        int take=Math.Min(53,bits),shift=bits-take;ulong top=0;
        if(!b.TryConsumeOps(6L*take+24))return false;
        for(int j=bits-1;j>=shift;j--)top=(top<<1)|((a[1+(j>>5)]>>(j&31))&1u);
        double lo=Math.ScaleB((double)top,shift-scale),hi=shift==0?lo:Math.ScaleB((double)(top+1),shift-scale);
        // Scaling into the subnormal range may itself round.
        if(lo==0||Math.ILogB(lo)<-1022)lo=Math.Max(0,Math.BitDecrement(lo));
        if(hi==0||Math.ILogB(hi)<-1022)hi=Math.BitIncrement(hi);
        res=TsWords.Negative(a)?new(-hi,-lo):new(lo,hi);return true;
    }
    private static TsInterval TsLn2
    {
        get{double a=BitConverter.UInt64BitsToDouble(0x3fe62e42fefa39efUL);return new(a,Math.BitIncrement(a));}
    }
    private static bool TsLnBase(TsInterval v,ref DslExecutionBudget b,out TsInterval result)
    {
        result=TsInterval.Invalid;
        if(!b.TryConsumeOps(245))return false;
        var one=new TsInterval(1);TsInterval u=(v-one)/(v+one);
        if(u.Lo<0)u=new(0,u.Hi);
        TsInterval u2=u*u,term=u,sum=new(0);
        for(int i=0;i<24;i++)
        {
            if(!b.TryConsumeOps(126))return false;
            sum=sum+term/new TsInterval(2*i+1);term=term*u2;
        }
        if(!b.TryConsumeOps(187))return false;
        TsInterval eps=new TsInterval(2)*term/(new TsInterval(49)*(one-u2)),x=new TsInterval(2)*sum;
        result=new(x.Lo,Math.BitIncrement(x.Hi+eps.Hi));return true;
    }
    private static bool TsLnD(double d,ref DslExecutionBudget b,out TsInterval result)
    {
        result=TsInterval.Invalid;
        if(!b.TryConsumeOps(63))return false;
        if(!double.IsFinite(d)||d<=0)return true;
        int e=Math.ILogB(d);double m=Math.ScaleB(d,-e);
        if(!TsLnBase(new(m),ref b,out TsInterval x))return false;
        result=x+new TsInterval(e)*TsLn2;return true;
    }
    private static bool TsLn(TsInterval v,ref DslExecutionBudget b,out TsInterval result)
    {
        result=TsInterval.Invalid;
        if(!b.TryConsumeOps(9))return false;
        if(!v.Positive)return true;
        if(!TsLnD(v.Lo,ref b,out TsInterval lo)||!TsLnD(v.Hi,ref b,out TsInterval hi))return false;
        result=new(lo.Lo,hi.Hi);return true;
    }
    private static bool TsLnNat(scoped ReadOnlySpan<uint> a,ref DslExecutionBudget b,out TsInterval result)
    {
        result=TsInterval.Invalid;int e=TsWords.Bits(a)-1;
        if(!TsMagnitude(a,e,ref b,out TsInterval m)||!b.TryConsumeOps(62)||!TsLnBase(m,ref b,out TsInterval baseLog))return false;
        result=baseLog+new TsInterval(e)*TsLn2;return true;
    }
    private static bool TsCertified(double raw,TsInterval exact)
    {
        if(!exact.Valid||!double.IsFinite(raw))return false;
        double cap=IndicatorDefaultConstants.MaxDoubleToDecimalMagnitude,limit=Math.BitDecrement(cap);
        if(Math.Abs(raw)>=cap||exact.Lo < -limit||exact.Hi>limit)return false;
        double min=exact.Lo<=0&&exact.Hi>=0?0:Math.Min(Math.Abs(exact.Lo),Math.Abs(exact.Hi));
        double tol=Math.BitDecrement(Math.Max(1e-8,1e-6*min));
        // Decimal conversion of a finite binary64 retains 15 significant digits;
        // the allowance also covers a rounded minimum decimal quantum.
        double narrowAllowance=Math.BitIncrement(Math.Max(1e-27,2e-14*Math.Abs(raw)));
        double error=Math.BitIncrement(Math.Max(Math.Abs(raw-exact.Lo),Math.Abs(raw-exact.Hi)));
        return Math.BitIncrement(error+narrowAllowance)<=tol;
    }
    private static MathResult<DslArrayHandle> TsFail(MathErrorCode error)=>MathResult<DslArrayHandle>.Fail(error);
    private static MathResult<DslArrayHandle> TsFinish(scoped ReadOnlySpan<double> values,
        ref DslExecutionBudget budget,ref DslArrayArena arena,scoped ReadOnlySpan<TsInterval> proof=default)
    {
        if(!budget.TryConsumeOps(40L*values.Length+8))return TsFail(MathErrorCode.BudgetExceeded);
        Span<decimal> staged=stackalloc decimal[values.Length];
        for(int i=0;i<values.Length;i++)
        {
            budget.ThrowIfCancellationRequested();
            var x=DslElementaryMath.NarrowDouble(values[i]);if(!x.IsOk)return TsFail(x.Error);
            if(!proof.IsEmpty)
            {
                if(!TsDecimalInterval(x.Value,ref budget,out TsInterval actual)
                    ||!budget.TryConsumeOps(80))return TsFail(MathErrorCode.BudgetExceeded);
                // A legal exact VAR output cannot fail this invariant: the log enclosure
                // has a universal midpoint bound and the actual decimal is bracketed.
                if(!TsCertifiedDecimal(actual,proof[i]))
                    throw new InvalidOperationException("Exact VAR output enclosure invariant");
            }
            staged[i]=x.Value;
        }
        budget.ThrowIfCancellationRequested();
        if(!arena.TryAllocate(values.Length,out DslArrayHandle handle,out Span<decimal> output))return TsFail(MathErrorCode.BudgetExceeded);
        staged.CopyTo(output);return MathResult<DslArrayHandle>.Ok(handle);
    }
    private static MathErrorCode TsDimensions(int count,decimal rawRows,decimal rawCols,decimal rawLag,
        out int t,out int k,out int p,out int d,out int m)
    {
        t=k=p=d=m=0;
        if(!DslMathValidation.TryReadInt32InRange(rawRows,1,DslArrayArena.MaxArrayLength,out t)
            ||!DslMathValidation.TryReadInt32InRange(rawCols,2,4,out k)
            ||!DslMathValidation.TryReadInt32InRange(rawLag,1,4,out p)
            ||t*k>512||(d=1+k*p)>16)return MathErrorCode.DomainError;
        if(t*k!=count)return MathErrorCode.DimensionMismatch;
        m=t-p;
        return m>d?MathErrorCode.None:MathErrorCode.DomainError;
    }


    private static MathErrorCode TsFillVar(scoped ReadOnlySpan<decimal> panel,int k,int p,int d,int m,
        scoped Span<double> design,scoped Span<double> response,ref DslExecutionBudget budget)
    {
        if(!budget.TryConsumeOps((long)m*(5*d+3*k+8)))return MathErrorCode.BudgetExceeded;
        for(int i=0;i<m;i++)
        {
            budget.ThrowIfCancellationRequested();
            int t=i+p,at=i*d;design[at]=1;
            var features=design.Slice(at+1,d-1);
            int source=(t-1)*k,dest=0;
            // Pre-sliced contiguous rows: inner compare/increment and conversion;
            // the existing 5 raw/feature ceiling also covers each lag's offsets.
            for(int l=0;l<p;l++,source-=k,dest+=k)
            {
                var block=panel.Slice(source,k);var target=features.Slice(dest,k);
                for(int j=0;j<k;j++)target[j]=(double)block[j];
            }
            var current=panel.Slice(t*k,k);var output=response.Slice(i*k,k);
            for(int j=0;j<k;j++)output[j]=(double)current[j];
        }
        return CompactQr(design,Span<double>.Empty,m,d,response,k,ref budget);
    }

    internal static MathResult<DslArrayHandle> TsVarCoef(scoped ReadOnlySpan<decimal> panel,
        decimal rows,decimal cols,decimal lag,ref DslExecutionBudget budget,ref DslArrayArena arena)
    {
        budget.ThrowIfCancellationRequested();
        var status=TsDimensions(panel.Length,rows,cols,lag,out _,out int k,out int p,out int d,out int m);
        if(status!=MathErrorCode.None)return TsFail(status);
        int size=m*(d+k);double[] qr=TsRent<double>(size);
        try
        {
            var y=qr.AsSpan(m*d,m*k);
            status=TsFillVar(panel,k,p,d,m,qr.AsSpan(0,m*d),y,ref budget);
            if(status!=MathErrorCode.None)return TsFail(status);
            Span<double> answer=stackalloc double[k*d];
            if(!budget.TryConsumeOps(5L*k*d+8))return TsFail(MathErrorCode.BudgetExceeded);
            for(int i=0;i<k;i++)for(int j=0;j<d;j++)answer[i*d+j]=y[j*k+i];
            return TsFinish(answer,ref budget,ref arena);
        }
        finally{TsReturn<double>(qr,size);}
    }

    private static void TsICRaw(int m,int k,int d,double logdet,scoped Span<double> values)
    {
        double ll=-0.5*m*(k*(Math.Log(MathConstants.TwoPi)+1)+logdet);
        int pars=k*d;double basis=-2*ll,lnm=Math.Log(m);
        values[0]=basis+2*pars;values[1]=basis+pars*lnm;
        values[2]=basis+2*pars*Math.Log(lnm);values[3]=ll;
    }
    private static bool TsICHull(int m,int k,int d,TsInterval logdet,scoped Span<TsInterval> values,
        ref DslExecutionBudget budget)
    {
        TsInterval twoPi=new(Math.BitDecrement(MathConstants.TwoPi),Math.BitIncrement(MathConstants.TwoPi));
        if(!TsLn(twoPi,ref budget,out TsInterval pi)||!TsLnD(m,ref budget,out TsInterval lnm)
            ||!TsLn(lnm,ref budget,out TsInterval lnln)||!budget.TryConsumeOps(460))return false;
        int pars=k*d;
        TsInterval ll=new TsInterval(-0.5*m)*(new TsInterval(k)*(pi+new TsInterval(1))+logdet);
        TsInterval basis=new TsInterval(-2)*ll;
        values[0]=basis+new TsInterval(2*pars);values[1]=basis+new TsInterval(pars)*lnm;
        values[2]=basis+new TsInterval(2*pars)*lnln;values[3]=ll;return true;
    }
    private static MathErrorCode TsOrdinaryVarIC(scoped ReadOnlySpan<decimal> panel,int k,int p,int d,int m,
        scoped Span<double> raw,ref DslExecutionBudget budget,out bool baseSucceeded)
    {
        baseSucceeded=false;int size=m*(d+k);double[] qr=TsRent<double>(size);
        try
        {
            var y=qr.AsSpan(m*d,m*k);
            var status=TsFillVar(panel,k,p,d,m,qr.AsSpan(0,m*d),y,ref budget);
            if(status!=MathErrorCode.None)return status;
            baseSucceeded=true;
            // Residual DF is decided only after certifying the exact design rank.
            if(m-d<k)return MathErrorCode.None;
            Span<double> cov=stackalloc double[k*k],e=stackalloc double[k];
            if(!budget.TryConsumeOps((long)m*(k*(6*d+3*p+12)+7*k*(k+1)/2+20)+8L*k*k+24))return MathErrorCode.BudgetExceeded;
            cov.Clear();
            for(int i=0;i<m;i++)
            {
                budget.ThrowIfCancellationRequested();int t=i+p;var current=panel.Slice(t*k,k);
                for(int j=0;j<k;j++)
                {
                    double a=y[j];int coefficient=k+j,source=(t-1)*k;
                    for(int l=0;l<p;l++,source-=k)
                    {
                        var block=panel.Slice(source,k);
                        for(int x=0;x<k;x++,coefficient+=k)a+=y[coefficient]*(double)block[x];
                    }
                    e[j]=(double)current[j]-a;
                }
                for(int j=0;j<k;j++)
                {
                    int row=j*k;for(int x=0;x<=j;x++)cov[row+x]+=e[j]*e[x];
                }
            }
            double scale=0;
            for(int j=0;j<k;j++)for(int x=0;x<=j;x++)
            {
                cov[j*k+x]/=m;if(x==j)scale=Math.Max(scale,cov[j*k+x]);
            }
            status=CholeskyLower(cov,k,scale,ref budget);
            if(status!=MathErrorCode.None)return status;
            status=LogDetFromCholesky(cov,k,out double ld,ref budget);
            if(status!=MathErrorCode.None)return status;
            if(!budget.TryConsumeOps(3*CostBlock+24))return MathErrorCode.BudgetExceeded;
            TsICRaw(m,k,d,ld,raw);return MathErrorCode.None;
        }
        finally{TsReturn<double>(qr,size);}
    }
    private static bool TsSchurStep(scoped Span<TsInterval> gram,int n,int k,ref DslExecutionBudget budget)
    {
        int off=n-k-1;
        if(!budget.TryConsumeOps(60L*off+60L*off*(off+1)/2+16L*off+24))return false;
        var pivot=gram[k*n+k];
        for(int j=k+1;j<n;j++)
        {
            budget.ThrowIfCancellationRequested();var q=gram[j*n+k]/pivot;
            for(int i=j;i<n;i++)
            {
                int row=i*n,cell=row+j;gram[cell]=gram[cell]-q*gram[row+k];
            }
        }
        return true;
    }
    // Uncertain precision is not a mathematical failure. Only the status on
    // return indicates budget; certified=false transfers to the exact Gram.
    private static MathErrorCode TsVarCertificate(scoped ReadOnlySpan<decimal> panel,int k,int p,int d,int m,
        scoped ReadOnlySpan<double> raw,MathErrorCode ordinary,ref DslExecutionBudget budget,out bool certified)
    {
        certified=false;int n=d+k;
        var gr=TsRent<TsInterval>(n*n);
        try
        {
            var g=gr.AsSpan(0,n*n);Span<TsInterval> row=stackalloc TsInterval[n];
            if(!budget.TryConsumeOps(n*n+12))return MathErrorCode.BudgetExceeded;
            g.Clear();row[0]=new(1);
            for(int i=0;i<m;i++)
            {
                budget.ThrowIfCancellationRequested();int t=i+p;
                if(!budget.TryConsumeOps(20L*n+60L*n*(n+1)/2+16))return MathErrorCode.BudgetExceeded;
                for(int l=1;l<=p;l++)for(int j=0;j<k;j++)
                    if(!TsDecimalInterval(panel[(t-l)*k+j],ref budget,out row[1+(l-1)*k+j]))return MathErrorCode.BudgetExceeded;
                for(int j=0;j<k;j++)if(!TsDecimalInterval(panel[t*k+j],ref budget,out row[d+j]))return MathErrorCode.BudgetExceeded;
                for(int j=0;j<n;j++)
                {
                    budget.ThrowIfCancellationRequested();int dst=j*n;
                    for(int x=0;x<=j;x++){int cell=dst+x;g[cell]=g[cell]+row[j]*row[x];}
                }
            }
            for(int j=0;j<d;j++)
            {
                if(!budget.TryConsumeOps(8))return MathErrorCode.BudgetExceeded;
                if(!g[j*n+j].Positive)return MathErrorCode.None;
                if(!TsSchurStep(g,n,j,ref budget))return MathErrorCode.BudgetExceeded;
            }
            if(!budget.TryConsumeOps(24L*k+100))return MathErrorCode.BudgetExceeded;
            var scale=new TsInterval(0);
            for(int j=d;j<n;j++){var a=g[j*n+j];if(!a.Valid)return MathErrorCode.None;scale=new(Math.Max(scale.Lo,a.Lo),Math.Max(scale.Hi,a.Hi));}
            var floor=scale*(new TsInterval(1)/new TsInterval(100000000000000d));
            TsInterval ld=new(0);
            for(int j=d;j<n;j++)
            {
                if(!budget.TryConsumeOps(150))return MathErrorCode.BudgetExceeded;
                var a=g[j*n+j];if(!a.Valid)return MathErrorCode.None;
                if(a.Hi<=0||a.Hi<=floor.Lo)
                {
                    certified=ordinary==MathErrorCode.DomainError;return certified?ordinary:MathErrorCode.None;
                }
                if(!(a.Lo>0&&a.Lo>floor.Hi))return MathErrorCode.None;
                if(!TsLn(a/new TsInterval(m),ref budget,out TsInterval v))return MathErrorCode.BudgetExceeded;
                ld=ld+v;if(!TsSchurStep(g,n,j,ref budget))return MathErrorCode.BudgetExceeded;
            }
            if(ordinary!=MathErrorCode.None)return MathErrorCode.None;
            Span<TsInterval> proof=stackalloc TsInterval[4];
            if(!TsICHull(m,k,d,ld,proof,ref budget)||!budget.TryConsumeOps(256))return MathErrorCode.BudgetExceeded;
            for(int i=0;i<4;i++)if(!TsCertified(raw[i],proof[i]))return MathErrorCode.None;
            certified=true;return MathErrorCode.None;
        }
        finally{TsReturn<TsInterval>(gr,n*n);}
    }
    private static MathErrorCode TsExactVarIC(scoped ReadOnlySpan<decimal> panel,int k,int p,int d,int m,
        scoped Span<double> answer,scoped Span<TsInterval> proof,ref DslExecutionBudget budget)
    {
        const int stride=14,sw=8,dw=TsWords.VarMinorWords,wide=2*dw;
        bool rankOnly=m-d<k;
        int n=rankOnly?d:d+k,gn=stride*n*(n+1)/2,wn=sw*n+2*sw,cn=3*212+n*n;
        int size=gn+wn+cn+5*dw+2*wide;
        uint[] rent=TsRent<uint>(size);
        try
        {
            var g=rent.AsSpan(0,gn);var row=rent.AsSpan(gn,sw*n);var prod=rent.AsSpan(gn+sw*n,2*sw);
            var crt=rent.AsSpan(gn+wn,cn);var values=rent.AsSpan(gn+wn+cn,5*dw);
            var left=rent.AsSpan(gn+wn+cn+5*dw,wide);var right=rent.AsSpan(gn+wn+cn+5*dw+wide,wide);
            Span<int> bits=stackalloc int[4],ix=stackalloc int[17];
            if(!TsExactVarScale(panel,bits,ref budget,out int s)
                ||!budget.TryConsumeOps(gn+12L*((gn+255)/256)+32))return MathErrorCode.BudgetExceeded;
            for(int off=0;off<g.Length;off+=256){budget.ThrowIfCancellationRequested();g.Slice(off,Math.Min(256,g.Length-off)).Clear();}for(int i=0;i<n;i++)ix[i]=i;
            if(!TsWords.Load(1m,s,row,bits,ref budget))return MathErrorCode.BudgetExceeded;
            for(int t=p;t<m+p;t++)
            {
                if(!budget.TryConsumeOps(12L*n+8))return MathErrorCode.BudgetExceeded;
                int at=1;
                for(int l=1;l<=p;l++)for(int j=0;j<k;j++,at++)
                    if(!TsWords.Load(panel[(t-l)*k+j],s,row.Slice(at*sw,sw),bits,ref budget))return MathErrorCode.BudgetExceeded;
                if(!rankOnly)
                    for(int j=0;j<k;j++)
                        if(!TsWords.Load(panel[t*k+j],s,row.Slice((d+j)*sw,sw),bits,ref budget))return MathErrorCode.BudgetExceeded;
                if(!TsWords.Accumulate(g,stride,row,sw,n,prod,ref budget))return MathErrorCode.BudgetExceeded;
            }
            var dd=values[..dw];var prev=values.Slice(dw,dw);var next=values.Slice(2*dw,dw);
            var max=values.Slice(3*dw,dw);var diag=values.Slice(4*dw,dw);
            if(!TsWords.Minor(g,stride,ix[..d],ix[..d],dd,crt,ref budget))return MathErrorCode.BudgetExceeded;
            if(TsWords.Length(dd)==0)return MathErrorCode.SingularMatrix;
            if(rankOnly)return MathErrorCode.DomainError;
            if(!TsWords.Copy(prev,dd,ref budget))return MathErrorCode.BudgetExceeded;
            max[0]=0;
            for(int j=0;j<k;j++)
            {
                if(!budget.TryConsumeOps(10))return MathErrorCode.BudgetExceeded;
                ix[d]=d+j;
                if(!TsWords.Minor(g,stride,ix[..(d+1)],ix[..(d+1)],diag,crt,ref budget)
                    ||!TsWords.Compare(diag,max,ref budget,out int cmp))return MathErrorCode.BudgetExceeded;
                if(cmp>0&&!TsWords.Copy(max,diag,ref budget))return MathErrorCode.BudgetExceeded;
            }
            ix[d]=d;
            for(int j=1;j<=k;j++)
            {
                if(!TsWords.Minor(g,stride,ix[..(d+j)],ix[..(d+j)],next,crt,ref budget))return MathErrorCode.BudgetExceeded;
                if(TsWords.Length(next)==0||TsWords.Negative(next))return MathErrorCode.DomainError;
                if(!TsWords.CrossCompare(next,dd,max,prev,14,left,right,ref budget,out int cmp))return MathErrorCode.BudgetExceeded;
                if(cmp<=0)return MathErrorCode.DomainError;
                if(!TsWords.Copy(prev,next,ref budget))return MathErrorCode.BudgetExceeded;
            }
            Span<uint> unit=stackalloc uint[8];
            if(!TsWords.Load(1m,s,unit,bits,ref budget)||!TsLnNat(prev,ref budget,out TsInterval last)
                ||!TsLnNat(dd,ref budget,out TsInterval first)||!TsLnNat(unit,ref budget,out TsInterval lnS)
                ||!TsLnD(m,ref budget,out TsInterval lnM)||!budget.TryConsumeOps(250))return MathErrorCode.BudgetExceeded;
            TsInterval ld=last-first-new TsInterval(k)*(lnM+new TsInterval(2)*lnS);
            if(!TsICHull(m,k,d,ld,proof,ref budget)||!budget.TryConsumeOps(80))return MathErrorCode.BudgetExceeded;
            // All legal determinant widths and m<=255 imply a midpoint error <6.3e-9.
            // TsFinish also certifies the actual, once-narrowed decimal against each full interval.
            for(int i=0;i<4;i++)answer[i]=proof[i].Middle;
            return MathErrorCode.None;
        }
        finally{TsReturn<uint>(rent,size);}
    }
    internal static MathResult<DslArrayHandle> TsVarIc(scoped ReadOnlySpan<decimal> panel,decimal rows,decimal cols,
        decimal lag,ref DslExecutionBudget budget,ref DslArrayArena arena)
    {
        budget.ThrowIfCancellationRequested();
        var status=TsDimensions(panel.Length,rows,cols,lag,out _,out int k,out int p,out int d,out int m);
        if(status!=MathErrorCode.None)return TsFail(status);
        Span<double> raw=stackalloc double[4];
        status=TsOrdinaryVarIC(panel,k,p,d,m,raw,ref budget,out bool baseSucceeded);
        if(!baseSucceeded||status==MathErrorCode.BudgetExceeded)return TsFail(status);
        Span<TsInterval> exactProof=stackalloc TsInterval[4];
        if(m-d<k)return TsFail(TsExactVarIC(panel,k,p,d,m,raw,exactProof,ref budget));
        var cert=TsVarCertificate(panel,k,p,d,m,raw,status,ref budget,out bool certified);
        if(cert==MathErrorCode.BudgetExceeded)return TsFail(cert);
        if(certified)return cert==MathErrorCode.None?TsFinish(raw,ref budget,ref arena):TsFail(cert);
        status=TsExactVarIC(panel,k,p,d,m,raw,exactProof,ref budget);
        return status==MathErrorCode.None?TsFinish(raw,ref budget,ref arena,exactProof):TsFail(status);
    }


    private struct EgRaw
    {
        internal MathErrorCode Error;
        internal double Stat,Bic;
    }
    private static MathErrorCode TsEgFirst(scoped ReadOnlySpan<decimal> x,scoped ReadOnlySpan<decimal> y,
        scoped Span<double> u,ref DslExecutionBudget b,out double alpha,out double beta)
    {
        alpha=beta=0;int t=x.Length;
        double[] qr=TsRent<double>(3*t);
        try
        {
            if(!b.TryConsumeOps(8L*t+8))return MathErrorCode.BudgetExceeded;
            var a=qr.AsSpan(0,2*t);var yy=qr.AsSpan(2*t,t);
            for(int i=0;i<t;i++)
            {
                if((i&31)==0)b.ThrowIfCancellationRequested();
                int at=2*i;a[at]=1;a[at+1]=(double)x[i];yy[i]=(double)y[i];
            }
            var error=CompactQr(a,Span<double>.Empty,t,2,yy,1,ref b);
            if(error!=MathErrorCode.None)return error;
            alpha=yy[0];beta=yy[1];
            if(!b.TryConsumeOps(10L*t+8))return MathErrorCode.BudgetExceeded;
            for(int i=0;i<t;i++){if((i&31)==0)b.ThrowIfCancellationRequested();u[i]=(double)y[i]-(alpha+beta*(double)x[i]);}
            return MathErrorCode.None;
        }
        finally{TsReturn<double>(qr,3*t);}
    }
    private static EgRaw TsEgQr(scoped ReadOnlySpan<double> u,int l,int p,ref DslExecutionBudget b)
    {
        int m=u.Length-1-l,h=p+1,size=m*(h+1);
        double[] qr=TsRent<double>(size);
        try
        {
            if(!b.TryConsumeOps(6L*m*(h+1)+3L*m+8))return new(){Error=MathErrorCode.BudgetExceeded};
            var a=qr.AsSpan(0,m*h);var yy=qr.AsSpan(m*h,m);
            int first=l+1;
            for(int i=0;i<m;i++)
            {
                if((i&7)==0)b.ThrowIfCancellationRequested();
                int t=first+i,at=i*h;double previous=u[t-1];a[at]=previous;
                for(int j=1;j<h;j++){int source=t-j;a[at+j]=u[source]-u[source-1];}
                yy[i]=u[t]-previous;
            }
            var error=CompactQr(a,Span<double>.Empty,m,h,yy,1,ref b);
            if(error!=MathErrorCode.None)return new(){Error=error};
            if(!b.TryConsumeOps(6L*(m-h)+6*Pairs(h)+14L*h+3*CostBlock+40))return new(){Error=MathErrorCode.BudgetExceeded};
            double ss=0;Span<double> v=stackalloc double[h];double ssInv=0;
            for(int i=h;i<m;i++){if((i&63)==0)b.ThrowIfCancellationRequested();ss+=yy[i]*yy[i];}
            if(ss==0)return new(){Error=MathErrorCode.DivisionByZero};
            for(int j=0;j<h;j++)
            {
                double q=j==0?1:0;
                for(int k=0;k<j;k++)q-=a[k*h+j]*v[k];
                v[j]=q/a[j*h+j];ssInv+=v[j]*v[j];
            }
            double se=Math.Sqrt(ss/(m-h)*ssInv);
            if(se==0)return new(){Error=MathErrorCode.DivisionByZero};
            double stat=yy[0]/se,bic=m*Math.Log(ss/m)+h*Math.Log(m);
            if(!double.IsFinite(stat)||!double.IsFinite(bic))return new(){Error=MathErrorCode.NonFiniteResult};
            return new(){Stat=stat,Bic=bic};
        }
        finally{TsReturn<double>(qr,size);}
    }

    // Lower triangular LDL, including the [0,0] inverse entry and the first
    // coefficient. The target is last. All rank pivots retain the same scale.
    private static bool TsEgInterval(scoped Span<TsInterval> g,int h,int m,ref DslExecutionBudget b,
        out bool certified,out TsInterval s,out TsInterval stat)
    {
        certified=false;s=stat=TsInterval.Invalid;int n=h+1;
        Span<TsInterval> inverse=stackalloc TsInterval[h],piv=stackalloc TsInterval[h];
        TsInterval sumG=new(0),sumV=new(0);
        for(int k=0;k<h;k++)
        {
            int off=h-k,tri=off*(off+1)/2;
            if(!b.TryConsumeOps(60L*k+132L*off+60L*tri+2*22+4*32+2*60+40))return false;
            int kRow=k*n;TsInterval dg=piv[k]=g[kRow+k],vr=new(k==0?1.0:0.0);
            if(!dg.Positive)return true;
            for(int j=0;j<k;j++)vr=vr-inverse[j]*g[kRow+j];
            inverse[k]=vr;sumG=sumG+vr*(g[h*n+k]/dg);sumV=sumV+vr*vr/dg;
            for(int j=k+1;j<=h;j++)
            {
                b.ThrowIfCancellationRequested();TsInterval q=g[j*n+k]/dg;
                for(int i=j;i<=h;i++)
                {
                    int row=i*n,cell=row+j;
                    g[cell]=g[cell]-q*g[row+k];
                }
            }
            for(int j=k+1;j<=h;j++){int cell=j*n+k;g[cell]=g[cell]/dg;}
        }
        if(!b.TryConsumeOps(6L*h+3*60+2*32+22+120+44))return false;
        double max=0;for(int j=0;j<h;j++)max=Math.Max(max,piv[j].Hi);
        // 1.000000000000001e-24 is a strict upper enclosure of exact 1e-24.
        double cutoff=Math.BitIncrement(1.000000000000001e-24*max);
        for(int j=0;j<h;j++)if(!(piv[j].Lo>cutoff))return true;
        s=g[h*n+h];if(!s.Positive)return true;
        stat=sumG/TsInterval.Root(sumV*s/new TsInterval(m-h));certified=stat.Valid;
        return true;
    }
    private static bool TsEgBicInterval(TsInterval cur,TsInterval prior,int m,int j,ref DslExecutionBudget b,
        out bool certified,out bool winner)
    {
        certified=winner=false;
        int pa=BitOperations.PopCount((uint)m)+BitOperations.Log2((uint)m);
        int pb=BitOperations.PopCount((uint)j)+BitOperations.Log2((uint)j);
        if(!b.TryConsumeOps(60+TsIntervalMultiplyRaw*(pa+pb+1L)+8L*(pa+pb)+32))return false;
        var cmp=TsInterval.Pow(cur/prior,m)*TsInterval.Pow(new(m),j);
        if(cmp.Valid&&cmp.Hi<1){certified=winner=true;}
        else if(cmp.Valid&&cmp.Lo>1)certified=true;
        return true;
    }
    private struct EgState
    {
        internal int Best,Next;
        internal double Alpha,Beta,BestStat,BestBic;
        internal TsInterval BestS;
        internal EgRaw Pending;
        internal bool HasPending,HasFirst,Exact;
    }
    // Both columns are sliced once to the same common sample. Each scalar row:
    // loop compare/increment, poll mask/compare, product and accumulation = 6.
    private static double TsDot(scoped ReadOnlySpan<double> a,scoped ReadOnlySpan<double> c,ref DslExecutionBudget b)
    {
        double sum=0;
        for(int i=0;i<a.Length;i++)
        {
            if((i&31)==0)b.ThrowIfCancellationRequested();
            sum+=a[i]*c[i];
        }
        return sum;
    }
    private static MathErrorCode TsEgSmall(scoped ReadOnlySpan<decimal> x,scoped ReadOnlySpan<decimal> y,int l,
        scoped Span<double> u,ref DslExecutionBudget b,ref EgState state,scoped Span<double> answer,out bool done)
    {
        done=false;int T=x.Length,m=T-l-1,n=l+2;
        if(!b.TryConsumeOps(46L*T+12))return MathErrorCode.BudgetExceeded;
        long sx=0,sy=0,sxx=0,sxy=0;
        for(int i=0;i<T;i++)
        {
            if((i&31)==0)b.ThrowIfCancellationRequested();
            if(x[i]<-32767||x[i]>32767||y[i]<-32767||y[i]>32767)return MathErrorCode.None;
            long a=(long)x[i],c=(long)y[i];
            if((decimal)a!=x[i]||(decimal)c!=y[i])return MathErrorCode.None;
            sx+=a;sy+=c;sxx+=a*a;sxy+=a*c;
        }
        Int128 D=(Int128)T*sxx-(Int128)sx*sx,B=(Int128)T*sxy-(Int128)sx*sy,C=(Int128)sx*sxy-(Int128)sy*sxx;
        if(D==0)return MathErrorCode.DivisionByZero;
        // The short integer optimization is a proof of exact arithmetic, not
        // a residual cutoff. Inputs outside the proof use the generic path.
        if(D>94906265||B<long.MinValue||B>long.MaxValue||C<long.MinValue||C>long.MaxValue
            ||16*T+8*(T+m*(l+2))+880+3072>53248)return MathErrorCode.None;
        double[] wbuf=TsRent<double>(2*T);
        try
        {
            if(!b.TryConsumeOps(24L*T+40))return MathErrorCode.BudgetExceeded;
            var w=wbuf.AsSpan(0,T);var du=wbuf.AsSpan(T,T);long last=0,max=0;
            for(int i=0;i<T;i++)
            {
                if((i&31)==0)b.ThrowIfCancellationRequested();
                Int128 v=D*(long)y[i]-B*(long)x[i]+C;
                if(v < -94906265 || v > 94906265)return MathErrorCode.None;
                long now=(long)v,diff=i==0?0:now-last;last=now;
                w[i]=now;du[i]=diff;max=Math.Max(max,Math.Max(Math.Abs(now),Math.Abs(diff)));
            }
            if(max==0)return MathErrorCode.DivisionByZero;
            if((Int128)(m+1)*max*max>(Int128)(1L<<53))return MathErrorCode.None;
            int firstMark=TsMark(ref b);var first=TsEgFirst(x,y,u,ref b,out state.Alpha,out state.Beta);TsPhaseEnd(-1,firstMark,0,ref b);
            if(first!=MathErrorCode.None)return first;
            state.HasFirst=true;
            Span<double> common=stackalloc double[n*n];Span<TsInterval> g=stackalloc TsInterval[n*n];
            for(int p=0;p<=l;p++)
            {
                TsEnterCandidate(p,ref b);int qrMark=TsMark(ref b);var qr=TsEgQr(u,l,p,ref b);TsPhaseEnd(p,qrMark,0,ref b);
                if(qr.Error==MathErrorCode.BudgetExceeded)return qr.Error;
                state.Next=p;state.Pending=qr;state.HasPending=true;
                if(qr.Error!=MathErrorCode.None){state.Exact=true;return MathErrorCode.None;}
                int gramMark=TsMark(ref b);int h=p+1,gn=h+1,tri=gn*(gn+1)/2,dots=p==0?3:2;
                // 6 per dot row; 20 per rolling update (indices, endpoints, loop);
                // 6 per lower triangle cell + 10 per row, 72 for the fixed setup.
                if(!b.TryConsumeOps(6L*m*dots+20L*p+6L*tri+10L*gn+72))return MathErrorCode.BudgetExceeded;
                int target=n-1,targetRow=target*n,sampleStart=l+1;
                var wcol=w.Slice(l,m);var zcol=du.Slice(sampleStart,m);
                if(p==0)
                {
                    common[0]=TsDot(wcol,wcol,ref b);
                    common[targetRow]=common[target]=TsDot(wcol,zcol,ref b);
                    common[targetRow+target]=TsDot(zcol,zcol,ref b);
                }
                else
                {
                    int pRow=p*n,previous=p==1?target:p-1;
                    var dcol=du.Slice(sampleStart-p,m);
                    common[pRow]=common[p]=TsDot(wcol,dcol,ref b);
                    common[pRow+target]=common[targetRow+p]=TsDot(dcol,zcol,ref b);
                    double endRight=du[T-p],startRight=du[sampleStart-p];
                    for(int j=1;j<=p;j++)
                    {
                        int a=j==1?target:j-1;
                        double v=common[a*n+previous]-du[T-j]*endRight;v+=du[sampleStart-j]*startRight;
                        common[pRow+j]=common[j*n+p]=v;
                    }
                }
                for(int i=0;i<=h;i++)
                {
                    int sourceRow=(i==h?target:i)*n,destRow=i*gn;
                    for(int j=0;j<=i;j++)g[destRow+j]=new(common[sourceRow+(j==h?target:j)]);
                }
                TsPhaseEnd(p,gramMark,1,ref b);int certMark=TsMark(ref b);if(!TsEgInterval(g[..(gn*gn)],h,m,ref b,out bool cert,out TsInterval s,out TsInterval stat))return MathErrorCode.BudgetExceeded;
                TsPhaseEnd(p,certMark,2,ref b);if(!cert||!TsCertified(qr.Stat,stat)){state.Exact=true;return MathErrorCode.None;}
                bool winner=true;
                if(state.Best>=0)
                {
                    int bicMark=TsMark(ref b);if(!TsEgBicInterval(s,state.BestS,m,p-state.Best,ref b,out bool compare,out winner))return MathErrorCode.BudgetExceeded;
                    TsPhaseEnd(p,bicMark,3,ref b);if(!compare||winner!=(qr.Bic<state.BestBic)){state.Exact=true;return MathErrorCode.None;}
                }
                if(winner){state.Best=p;state.BestS=s;state.BestStat=qr.Stat;state.BestBic=qr.Bic;}
                state.HasPending=false;state.Next=p+1;TsPhaseBest(p,state.Best);
            }
            int projectionMark=TsMark(ref b);if(!b.TryConsumeOps(512))return MathErrorCode.BudgetExceeded;
            TsInterval alpha=new TsInterval(-(double)C)/new TsInterval((double)D),beta=new TsInterval((double)B)/new TsInterval((double)D);
            // Integer-to-binary conversion is itself enclosed for boundary-size B,C.
            if(C < -(Int128)(1L<<53)||C>(Int128)(1L<<53)||B<-(Int128)(1L<<53)||B>(Int128)(1L<<53)
                ||!TsCertified(state.Alpha,alpha)||!TsCertified(state.Beta,beta))return MathErrorCode.None;
            var cv=new TsInterval(-TsCvConstantNumerator)/new TsInterval(TsCvConstantDenominator)
                -new TsInterval(TsCvLinearNumerator)/new TsInterval(TsCvLinearDenominator*m)
                -new TsInterval(TsCvQuadraticNumerator)/new TsInterval(TsCvQuadraticDenominator*m*m);
            if(!TsCertified(TsCv(m),cv))return MathErrorCode.None;
            answer[0]=state.BestStat;answer[1]=state.Beta;answer[2]=state.Alpha;answer[3]=TsCv(m);
            TsPhaseEnd(-1,projectionMark,1,ref b);done=true;return MathErrorCode.None;
        }
        finally{TsReturn<double>(wbuf,2*T);}
    }
    // Approved exact decimal CV coefficients shared by ordinary, interval and rational paths.
    private const int TsCvConstantNumerator=333613,TsCvConstantDenominator=100000;
    private const int TsCvLinearNumerator=61101,TsCvLinearDenominator=10000;
    private const int TsCvQuadraticNumerator=6823,TsCvQuadraticDenominator=1000;
    private const double TsCvConstant=(double)TsCvConstantNumerator/TsCvConstantDenominator;
    private const double TsCvLinear=(double)TsCvLinearNumerator/TsCvLinearDenominator;
    private const double TsCvQuadratic=(double)TsCvQuadraticNumerator/TsCvQuadraticDenominator;
    private const int TsIntervalMultiplyRaw=32; // primitive interval arithmetic, not a special-function fee
    private static double TsCv(int m)=>-TsCvConstant-TsCvLinear/m-TsCvQuadratic/((double)m*m);


    private static Span<uint> TsMoment(Span<uint> a,int i)=>a.Slice(i*TsWords.RowWords,TsWords.RowWords);
    // w/T = D*Y - B*X + C; Q/T = D*S. Both identities are exact.
    private static bool TsResidual(scoped ReadOnlySpan<decimal> x,scoped ReadOnlySpan<decimal> y,int t,int s,
        scoped Span<uint> mom,scoped Span<uint> prod,scoped Span<uint> w,scoped Span<int> bits,ref DslExecutionBudget b)
    {
        var a=TsMoment(mom,4);var c=TsMoment(mom,5);
        return b.TryConsumeOps(28)&&TsWords.Load(x[t],s,a,bits,ref b)&&TsWords.Load(y[t],s,c,bits,ref b)
            &&TsWords.Multiply(w,TsMoment(mom,6),c,ref b)&&TsWords.Multiply(prod,TsMoment(mom,7),a,ref b)
            &&TsWords.Add(w,prod,true,ref b)&&TsWords.Add(w,TsMoment(mom,8),false,ref b);
    }
    private static MathErrorCode TsEgPrepare(scoped ReadOnlySpan<decimal> x,scoped ReadOnlySpan<decimal> y,
        scoped Span<uint> mom,ref DslExecutionBudget b,out int s,out int common,out int scaleBits)
    {
        const int sw=TsWords.RowWords;s=common=scaleBits=0;int T=x.Length;
        var sx=TsMoment(mom,0);var sy=TsMoment(mom,1);var sxx=TsMoment(mom,2);var sxy=TsMoment(mom,3);
        var a=TsMoment(mom,4);var c=TsMoment(mom,5);var D=TsMoment(mom,6);var B=TsMoment(mom,7);var C=TsMoment(mom,8);
        Span<uint> prod=stackalloc uint[2*sw];Span<int> bits=stackalloc int[4];
        if(!b.TryConsumeOps(16L*T+mom.Length+33))return MathErrorCode.BudgetExceeded;
        mom.Clear();
        for(int i=0;i<T;i++)
        {
            if((i&31)==0)b.ThrowIfCancellationRequested();
            s=Math.Max(s,TsWords.ScaleOf(x[i],bits));s=Math.Max(s,TsWords.ScaleOf(y[i],bits));
        }
        for(int i=0;i<T;i++)
        {
            if(!b.TryConsumeOps(28)||!TsWords.Load(x[i],s,a,bits,ref b)||!TsWords.Load(y[i],s,c,bits,ref b)
                ||!TsWords.Add(sx,a,false,ref b)||!TsWords.Add(sy,c,false,ref b)
                ||!TsWords.Multiply(prod,a,a,ref b)||!TsWords.Add(sxx,prod,false,ref b)
                ||!TsWords.Multiply(prod,a,c,ref b)||!TsWords.Add(sxy,prod,false,ref b))return MathErrorCode.BudgetExceeded;
        }
        if(!TsWords.Copy(D,sxx,ref b)||!TsWords.Scale(D,(uint)T,ref b)
            ||!TsWords.Multiply(prod,sx,sx,ref b)||!TsWords.Add(D,prod,true,ref b))return MathErrorCode.BudgetExceeded;
        if(TsWords.Length(D)==0)return MathErrorCode.DivisionByZero;
        if(!TsWords.Copy(B,sxy,ref b)||!TsWords.Scale(B,(uint)T,ref b)
            ||!TsWords.Multiply(prod,sx,sy,ref b)||!TsWords.Add(B,prod,true,ref b)
            ||!TsWords.Multiply(C,sx,sxy,ref b)||!TsWords.Multiply(prod,sy,sxx,ref b)
            ||!TsWords.Add(C,prod,true,ref b)||!TsWords.Load(1m,s,a,bits,ref b)
            ||!TsWords.Multiply(sxx,D,a,ref b)||!TsWords.CommonDecimalPower(sxx,180,sx,ref b,out common))
            return MathErrorCode.BudgetExceeded;
        bool nonflat=false;int max=0;
        for(int i=0;i<T;i++)
        {
            if(!b.TryConsumeOps(20)||!TsResidual(x,y,i,s,mom,prod,sy,bits,ref b))return MathErrorCode.BudgetExceeded;
            int width=TsWords.Bits(sy);nonflat|=width!=0;max=Math.Max(max,width);
            if(common>0&&!TsWords.CommonDecimalPower(sy,common,sx,ref b,out common))return MathErrorCode.BudgetExceeded;
        }
        if(!nonflat)return MathErrorCode.DivisionByZero;
        if(!TsWords.Copy(TsMoment(mom,9),sxx,ref b)||!TsWords.Reduce(TsMoment(mom,9),common,ref b))return MathErrorCode.BudgetExceeded;
        // Removing 10^common removes at least 3*common binary bits.
        scaleBits=Math.Max(0,max-3*common);return MathErrorCode.None;
    }
    private static bool TsEgGenericInterval(scoped ReadOnlySpan<decimal> x,scoped ReadOnlySpan<decimal> y,int l,int p,int s,
        int common,int scaleBits,scoped Span<uint> mom,ref DslExecutionBudget b,out bool cert,out TsInterval sse,out TsInterval stat)
    {
        cert=false;sse=stat=TsInterval.Invalid;const int sw=TsWords.RowWords;int n=p+2,m=x.Length-l-1;
        var gr=TsRent<TsInterval>(n*n);
        try
        {
            var g=gr.AsSpan(0,n*n);
            Span<TsInterval> ring=stackalloc TsInterval[n],row=stackalloc TsInterval[n];
            Span<uint> prod=stackalloc uint[2*sw],w=stackalloc uint[sw];Span<int> bits=stackalloc int[4];
            if(!b.TryConsumeOps(n*n+8))return false;g.Clear();
            for(int t=0;t<x.Length;t++)
            {
                if(!b.TryConsumeOps(22)||!TsResidual(x,y,t,s,mom,prod,w,bits,ref b)||!TsWords.Reduce(w,common,ref b)
                    ||!TsMagnitude(w,scaleBits,ref b,out TsInterval value))return false;
                ring[t%n]=value;if(t<l+1)continue;
                if(!b.TryConsumeOps(40L*n+60L*n*(n+1)/2+16))return false;
                row[0]=ring[(t-1)%n];
                for(int j=0;j<=p;j++)row[j==0?n-1:j]=ring[(t-j)%n]-ring[(t-j-1)%n];
                for(int i=0;i<n;i++)
                {
                    b.ThrowIfCancellationRequested();int dst=i*n;
                    for(int j=0;j<=i;j++){int cell=dst+j;g[cell]=g[cell]+row[i]*row[j];}
                }
            }
            return TsEgInterval(g,p+1,m,ref b,out cert,out sse,out stat);
        }
        finally{TsReturn<TsInterval>(gr,n*n);}
    }
    private static int TsPrefixOffset(int h)=>3*h+19*h*(h-1);
    private static Span<uint> TsPrefix(Span<uint> a,int h)
        =>a.Slice(TsPrefixOffset(h),TsPrefixOffset(h+1)-TsPrefixOffset(h));
    private static MathErrorCode TsEgMinors(scoped ReadOnlySpan<decimal> x,scoped ReadOnlySpan<decimal> y,
        int l,int p,int s,int common,scoped Span<uint> mom,scoped Span<uint> current,ref DslExecutionBudget b)
    {
        const int sw=TsWords.RowWords,dw=TsWords.EgMinorWords,wide=TsWords.WideWords;
        int h=p+1,n=h+1,gn=39*n*(n+1)/2,wn=sw*(2*n+2),cn=3*384+n*n,dsN=TsPrefixOffset(h+1);
        int size=gn+wn+cn+dsN+2*wide;
        var rent=TsRent<uint>(size);
        try
        {
            var g=rent.AsSpan(0,gn);var work=rent.AsSpan(gn,wn);
            var ring=work[..(n*sw)];var row=work.Slice(n*sw,n*sw);var prod=work.Slice(2*n*sw,2*sw);
            var crt=rent.AsSpan(gn+wn,cn);var ds=rent.AsSpan(gn+wn+cn,dsN);
            var left=rent.AsSpan(gn+wn+cn+dsN,wide);var right=rent.AsSpan(gn+wn+cn+dsN+wide,wide);
            Span<int> bits=stackalloc int[4],ix=stackalloc int[10],jx=stackalloc int[10];
            if(!b.TryConsumeOps(gn+12L*((gn+255)/256)+8))return MathErrorCode.BudgetExceeded;for(int off=0;off<g.Length;off+=256){b.ThrowIfCancellationRequested();g.Slice(off,Math.Min(256,g.Length-off)).Clear();}
            for(int t=0;t<x.Length;t++)
            {
                if(!b.TryConsumeOps(25))return MathErrorCode.BudgetExceeded;
                var w=ring.Slice((t%n)*sw,sw);
                if(!TsResidual(x,y,t,s,mom,prod,w,bits,ref b)||!TsWords.Reduce(w,common,ref b))return MathErrorCode.BudgetExceeded;
                if(t<l+1)continue;
                if(!TsWords.Copy(row,ring.Slice(((t-1)%n)*sw,sw),ref b))return MathErrorCode.BudgetExceeded;
                for(int j=0;j<=p;j++)
                {
                    if(!b.TryConsumeOps(31))return MathErrorCode.BudgetExceeded;
                    var dv=row.Slice((j==0?n-1:j)*sw,sw);
                    if(!TsWords.Copy(dv,ring.Slice(((t-j)%n)*sw,sw),ref b)
                        ||!TsWords.Add(dv,ring.Slice(((t-j-1)%n)*sw,sw),true,ref b))return MathErrorCode.BudgetExceeded;
                }
                if(!TsWords.Accumulate(g,39,row,sw,n,prod,ref b))return MathErrorCode.BudgetExceeded;
            }
            if(!b.TryConsumeOps(4L*n+18))return MathErrorCode.BudgetExceeded;
            TsWords.Small(TsPrefix(ds,0),1);
            for(int i=0;i<n;i++)ix[i]=jx[i]=i;
            int max=1;
            for(int i=1;i<=h;i++)
            {
                var next=TsPrefix(ds,i);
                if(!TsWords.Minor(g,39,ix[..i],jx[..i],next,crt,ref b))return MathErrorCode.BudgetExceeded;
                if(TsWords.Length(next)==0)return MathErrorCode.SingularMatrix;
                if(i>1)
                {
                    if(!TsWords.CrossCompare(next,TsPrefix(ds,max-1),TsPrefix(ds,max),TsPrefix(ds,i-1),0,left,right,ref b,out int cmp))
                        return MathErrorCode.BudgetExceeded;
                    if(cmp>0)max=i;
                }
            }
            for(int i=1;i<=h;i++)
            {
                if(!TsWords.CrossCompare(TsPrefix(ds,i),TsPrefix(ds,max-1),TsPrefix(ds,max),TsPrefix(ds,i-1),24,left,right,ref b,out int cmp))
                    return MathErrorCode.BudgetExceeded;
                if(cmp<=0)return MathErrorCode.SingularMatrix;
            }
            var F=current.Slice(dw,dw);
            if(!TsWords.Copy(current[..dw],TsPrefix(ds,h),ref b)
                ||!TsWords.Minor(g,39,ix[..n],jx[..n],F,crt,ref b))return MathErrorCode.BudgetExceeded;
            if(TsWords.Length(F)==0)return MathErrorCode.DivisionByZero;
            if(!TsWords.Minor(g,39,ix.Slice(1,h-1),jx.Slice(1,h-1),current.Slice(2*dw,dw),crt,ref b))
                return MathErrorCode.BudgetExceeded;
            jx[0]=h;
            if(!TsWords.Minor(g,39,ix[..h],jx[..h],current.Slice(3*dw,dw),crt,ref b))return MathErrorCode.BudgetExceeded;
            return MathErrorCode.None;
        }
        finally{TsReturn<uint>(rent,size);}
    }
    private static MathErrorCode TsEgExactCandidate(scoped ReadOnlySpan<decimal> x,scoped ReadOnlySpan<decimal> y,
        int l,int p,int s,int common,scoped Span<uint> mom,scoped Span<uint> best,ref bool haveBest,
        ref EgState state,EgRaw raw,ref DslExecutionBudget b)
    {
        const int dw=TsWords.EgMinorWords,wide=TsWords.WideWords;
        // A formerly ordinary-only winner is replayed only at the first
        // inconclusive comparison, never before a candidate passes rank/SSE.
        uint[] cur=TsRent<uint>(4*dw);
        try
        {
            var values=cur.AsSpan(0,4*dw);
            int exactMark=TsMark(ref b);var status=TsEgMinors(x,y,l,p,s,common,mom,values,ref b);if(status!=MathErrorCode.None)return status;
            if(state.Best>=0&&!haveBest)
            {
                status=TsEgMinors(x,y,l,state.Best,s,common,mom,best,ref b);
                if(status!=MathErrorCode.None)return status;haveBest=true;
            }
            TsPhaseEnd(p,exactMark,1,ref b);int sign=-1;int bicMark=TsMark(ref b);
            if(haveBest)
            {
                uint[] work=TsRent<uint>(2*wide);
                try
                {
                    var a=work.AsSpan(0,wide);var c=work.AsSpan(wide,wide);
                    if(!TsWords.Multiply(a,values.Slice(dw,dw),best[..dw],ref b)
                        ||!TsWords.Multiply(c,values[..dw],best.Slice(dw,dw),ref b)
                        ||!TsWords.Bic(a,c,x.Length-1-l,p-state.Best,ref b,out sign,out _))return MathErrorCode.BudgetExceeded;
                }
                finally{TsReturn<uint>(work,2*wide);}
            }
            TsPhaseEnd(p,bicMark,3,ref b);int retainMark=TsMark(ref b);if(sign<0)
            {
                for(int i=0;i<4;i++)if(!TsWords.Copy(best.Slice(i*dw,dw),values.Slice(i*dw,dw),ref b))return MathErrorCode.BudgetExceeded;
                haveBest=true;state.Best=p;state.BestStat=raw.Error==MathErrorCode.None?raw.Stat:double.NaN;
            }
            TsPhaseEnd(p,retainMark,4,ref b);TsPhaseBest(p,state.Best);return MathErrorCode.None;
        }
        finally{TsReturn<uint>(cur,4*dw);}
    }
    private static bool TsRatioProof(scoped ReadOnlySpan<uint> n,scoped ReadOnlySpan<uint> d,bool negate,
        ref DslExecutionBudget b,out TsInterval result)
    {
        result=TsInterval.Invalid;int scale=Math.Max(TsWords.Bits(n),TsWords.Bits(d));
        if(!TsMagnitude(n,scale,ref b,out TsInterval a)||!TsMagnitude(d,scale,ref b,out TsInterval c)
            ||!b.TryConsumeOps(80))return false;
        result=(negate?new TsInterval(-a.Hi,-a.Lo):a)/c;return true;
    }
    private static MathErrorCode TsEgGeneric(scoped ReadOnlySpan<decimal> x,scoped ReadOnlySpan<decimal> y,int l,
        scoped Span<double> u,ref EgState state,scoped Span<double> answer,ref DslExecutionBudget b)
    {
        const int sw=TsWords.RowWords,dw=TsWords.EgMinorWords,wide=TsWords.WideWords;int m=x.Length-1-l;
        Span<uint> mom=stackalloc uint[10*sw];
        int sourceMark=TsMark(ref b);var status=TsEgPrepare(x,y,mom,ref b,out int s,out int common,out int scaleBits);TsPhaseEnd(-1,sourceMark,0,ref b);
        if(status!=MathErrorCode.None)return status;
        if(!state.HasFirst)
        {
            int firstMark=TsMark(ref b);status=TsEgFirst(x,y,u,ref b,out state.Alpha,out state.Beta);TsPhaseEnd(-1,firstMark,0,ref b);
            if(status!=MathErrorCode.None)return status;
        }
        uint[]? retained=null;bool haveBest=false;
        try
        {
            for(int p=state.Next;p<=l;p++)
            {
                TsEnterCandidate(p,ref b);int qrMark=TsMark(ref b);EgRaw qr=state.HasPending?state.Pending:TsEgQr(u,l,p,ref b);state.HasPending=false;TsPhaseEnd(p,qrMark,0,ref b);
                if(qr.Error==MathErrorCode.BudgetExceeded)return qr.Error;
                if(!state.Exact)
                {
                    if(qr.Error==MathErrorCode.None)
                    {
                        int certMark=TsMark(ref b);
                        if(!TsEgGenericInterval(x,y,l,p,s,common,scaleBits,mom,ref b,out bool cert,out TsInterval se,out TsInterval stat))
                            return MathErrorCode.BudgetExceeded;
                        TsPhaseEnd(p,certMark,2,ref b);
                        if(cert&&TsCertified(qr.Stat,stat))
                        {
                            bool winner=true,compare=true;
                            if(state.Best>=0)
                            {
                                int bicMark=TsMark(ref b);
                                if(!TsEgBicInterval(se,state.BestS,m,p-state.Best,ref b,out compare,out winner))
                                    return MathErrorCode.BudgetExceeded;
                                TsPhaseEnd(p,bicMark,3,ref b);
                            }
                            if(compare&&(state.Best<0||winner==(qr.Bic<state.BestBic)))
                            {
                                if(winner){state.Best=p;state.BestS=se;state.BestStat=qr.Stat;state.BestBic=qr.Bic;}
                                TsPhaseBest(p,state.Best);
                                continue;
                            }
                        }
                    }
                    state.Exact=true;
                }
                retained??=TsRent<uint>(4*dw);
                status=TsEgExactCandidate(x,y,l,p,s,common,mom,retained.AsSpan(0,4*dw),ref haveBest,ref state,qr,ref b);
                if(status!=MathErrorCode.None)return status;
            }
            int projectionMark=TsMark(ref b);if(!TsRatioProof(TsMoment(mom,7),TsMoment(mom,6),false,ref b,out TsInterval beta)
                ||!TsRatioProof(TsMoment(mom,8),TsMoment(mom,2),true,ref b,out TsInterval alpha))return MathErrorCode.BudgetExceeded;
            bool betaOk=TsCertified(state.Beta,beta),alphaOk=TsCertified(state.Alpha,alpha);
            answer[0]=state.BestStat;answer[1]=state.Beta;answer[2]=state.Alpha;answer[3]=TsCv(m);
            if(haveBest||!betaOk||!alphaOk)
            {
                uint[] work=TsRent<uint>(3*wide+4);
                try
                {
                    var a=work.AsSpan(0,wide);var c=work.AsSpan(wide,wide);var tmp=work.AsSpan(2*wide,wide+4);
                    if(haveBest)
                    {
                        var best=retained!.AsSpan(0,4*dw);var N=best.Slice(3*dw,dw);
                        if(!TsWords.Multiply(a,N,N,ref b)||!TsWords.Scale(a,(uint)(m-state.Best-1),ref b)
                            ||!TsWords.Multiply(c,best.Slice(dw,dw),best.Slice(2*dw,dw),ref b)
                            ||!TsWords.Project(a,c,true,TsWords.Negative(N),tmp,ref b,out double stat))
                            return MathErrorCode.BudgetExceeded;
                        // The selected recovered statistic is rounded exactly.



                        answer[0]=stat;
                    }
                    if((haveBest||!betaOk)&&!TsWords.Project(TsMoment(mom,7),TsMoment(mom,6),false,TsWords.Negative(TsMoment(mom,7)),tmp,ref b,out answer[1]))
                        return MathErrorCode.BudgetExceeded;
                    if((haveBest||!alphaOk)&&!TsWords.Project(TsMoment(mom,8),TsMoment(mom,2),false,!TsWords.Negative(TsMoment(mom,8)),tmp,ref b,out answer[2]))
                        return MathErrorCode.BudgetExceeded;
                    Span<uint> cvn=stackalloc uint[3],cvd=stackalloc uint[3];
                    if(!b.TryConsumeOps(33))return MathErrorCode.BudgetExceeded;
                    TsWords.Small(cvn,(ulong)TsCvConstantNumerator*(uint)m*(uint)m
                        +(ulong)TsCvLinearNumerator*(TsCvConstantDenominator/TsCvLinearDenominator)*(uint)m
                        +(ulong)TsCvQuadraticNumerator*(TsCvConstantDenominator/TsCvQuadraticDenominator));
                    TsWords.Small(cvd,(ulong)TsCvConstantDenominator*(uint)m*(uint)m);
                    if(!TsWords.Project(cvn,cvd,false,true,tmp,ref b,out answer[3]))return MathErrorCode.BudgetExceeded;
                }
                finally{TsReturn<uint>(work,3*wide+4);}
            }
            TsPhaseEnd(-1,projectionMark,1,ref b);return MathErrorCode.None;
        }
        finally{if(retained!=null)TsReturn<uint>(retained,4*dw);}
    }

    internal static MathResult<DslArrayHandle> TsEgCoint(scoped ReadOnlySpan<decimal> y,scoped ReadOnlySpan<decimal> x,
        decimal maxLag,ref DslExecutionBudget budget,ref DslArrayArena arena)
    {
        budget.ThrowIfCancellationRequested();
        if(!DslMathValidation.TryReadInt32InRange(maxLag,0,8,out int l)||x.Length>512||y.Length>512)
            return TsFail(MathErrorCode.DomainError);
        if(x.Length!=y.Length)return TsFail(MathErrorCode.DimensionMismatch);
        if(x.Length-1-l<=l+2)return TsFail(MathErrorCode.DomainError);
        double[] residuals=TsRent<double>(x.Length);
        try
        {
            var u=residuals.AsSpan(0,x.Length);var state=new EgState(){Best=-1};Span<double> values=stackalloc double[4];
            var status=TsEgSmall(x,y,l,u,ref budget,ref state,values,out bool done);
            if(status!=MathErrorCode.None)return TsFail(status);
            if(!done)
            {
                status=TsEgGeneric(x,y,l,u,ref state,values,ref budget);
                if(status!=MathErrorCode.None)return TsFail(status);
            }
            int finishMark=TsMark(ref budget);var completed=TsFinish(values,ref budget,ref arena);TsPhaseEnd(-1,finishMark,2,ref budget);return completed;
        }
        finally{TsReturn<double>(residuals,x.Length);}
    }

    // Internal precision-handoff hook: tests can force the final digit stage
    // on small rational comparisons, without exposing a DSL argument.
    internal static MathResult<decimal> TsEgCompareForTest(uint numerator,uint denominator,int m,int j,int lastBits,
        ref DslExecutionBudget budget,out bool usedDigits)
    {
        usedDigits=false;if(numerator==0||denominator==0||m<4||m>503||j<1||j>8||lastBits<32||lastBits>8192)return MathResult<decimal>.Fail(MathErrorCode.DomainError);
        Span<uint> a=stackalloc uint[5],c=stackalloc uint[5];TsWords.Small(a,numerator);TsWords.Small(c,denominator);
        return TsWords.Bic(a,c,m,j,ref budget,out int sign,out usedDigits,lastBits)?MathResult<decimal>.Ok(sign):MathResult<decimal>.Fail(MathErrorCode.BudgetExceeded);
    }
    // Test-only tracking is opt-in and thread-local. Production rents remain
    // the shared pool with no additional allocation or buffer lifetime.
    internal struct TsPoolStats
    {
        internal int Logical, Rounded, PeakLogical, PeakRounded, Largest, Rents, Returns;
    }
    [ThreadStatic] private static bool s_tsMeasure;
    [ThreadStatic] private static TsPoolStats s_tsPoolStats;
    internal static void TsBeginPoolMeasurement(){s_tsPoolStats=default;s_tsMeasure=true;}
    internal static TsPoolStats TsEndPoolMeasurement(){s_tsMeasure=false;return s_tsPoolStats;}
    private static T[] TsRent<T>(int n)
    {
        T[] result=LargeBufferPool<T>.Rent(n);
        if(s_tsMeasure)
        {
            int width=System.Runtime.CompilerServices.Unsafe.SizeOf<T>();
            s_tsPoolStats.Logical+=width*n;s_tsPoolStats.Rounded+=width*result.Length;
            s_tsPoolStats.PeakLogical=Math.Max(s_tsPoolStats.PeakLogical,s_tsPoolStats.Logical);
            s_tsPoolStats.PeakRounded=Math.Max(s_tsPoolStats.PeakRounded,s_tsPoolStats.Rounded);
            s_tsPoolStats.Largest=Math.Max(s_tsPoolStats.Largest,width*result.Length);
            s_tsPoolStats.Rents++;
        }
        return result;
    }
    private static void TsReturn<T>(T[] a,int n)
    {
        LargeBufferPool<T>.Return(a,false);
        if(s_tsMeasure)
        {
            int width=System.Runtime.CompilerServices.Unsafe.SizeOf<T>();
            s_tsPoolStats.Logical-=width*n;s_tsPoolStats.Rounded-=width*a.Length;s_tsPoolStats.Returns++;
        }
    }

    internal static MathResult<decimal> TsProjectForTest(scoped ReadOnlySpan<uint> numerator,
        scoped ReadOnlySpan<uint> denominator,bool root,bool negative,ref DslExecutionBudget budget)
    {
        if(numerator.IsEmpty||denominator.IsEmpty||TsWords.Length(denominator)==0
            ||TsWords.Length(numerator)>762||TsWords.Length(denominator)>762)
            return MathResult<decimal>.Fail(MathErrorCode.DomainError);
        int size=TsWords.Length(denominator)+4;uint[] work=TsRent<uint>(size);
        try
        {
            if(!TsWords.Project(numerator,denominator,root,negative,work,ref budget,out double raw))
                return MathResult<decimal>.Fail(MathErrorCode.BudgetExceeded);
            return DslElementaryMath.NarrowDouble(raw);
        }
        finally{TsReturn(work,size);}
    }
    internal static MathResult<decimal> TsThresholdForTest(scoped ReadOnlySpan<uint> max,int power,
        ref DslExecutionBudget budget)
    {
        if(power!=14&&power!=24)return MathResult<decimal>.Fail(MathErrorCode.DomainError);
        Span<uint> one=stackalloc uint[3],left=stackalloc uint[7],right=stackalloc uint[7];TsWords.Small(one,1);
        return TsWords.CrossCompare(one,one,max,one,power,left,right,ref budget,out int cmp)
            ?MathResult<decimal>.Ok(cmp>0?1:0):MathResult<decimal>.Fail(MathErrorCode.BudgetExceeded);
    }
    internal static MathResult<decimal> TsBicWordsForTest(scoped Span<uint> a,scoped Span<uint> c,int m,int j,
        ref DslExecutionBudget budget)
        =>TsWords.Bic(a,c,m,j,ref budget,out int sign,out _,32)
            ?MathResult<decimal>.Ok(sign):MathResult<decimal>.Fail(MathErrorCode.BudgetExceeded);

    internal struct TsCandidateReceipt
    {
        internal int Before,After,Qr,Gram,Certificate,Bic,Retention,Best,Visits;
    }
    [System.Runtime.CompilerServices.InlineArray(9)]
    internal struct TsCandidateReceipts { private TsCandidateReceipt _first; }
    internal struct TsPhaseTrace
    {
        internal TsCandidateReceipts Candidates;
        internal int InputAndFirst,Projection,Narrow,Reached;
    }
    [ThreadStatic] private static bool s_tsPhaseOn;
    [ThreadStatic] private static TsPhaseTrace s_tsPhases;
    [ThreadStatic] private static System.Threading.CancellationTokenSource? s_tsCancelSource;
    [ThreadStatic] private static int s_tsCancelP;
    internal static void TsBeginPhaseTrace(System.Threading.CancellationTokenSource? cancel=null,int candidate=-1)
    {
        s_tsPhases=default;s_tsPhaseOn=true;s_tsCancelSource=cancel;s_tsCancelP=candidate;
    }
    internal static TsPhaseTrace TsEndPhaseTrace()
    {
        s_tsPhaseOn=false;s_tsCancelSource=null;return s_tsPhases;
    }
    private static int TsMark(ref DslExecutionBudget b)=>s_tsPhaseOn?b.RemainingOps:0;
    private static void TsEnterCandidate(int p,ref DslExecutionBudget b)
    {
        if(s_tsPhaseOn)
        {
            ref TsCandidateReceipt r=ref s_tsPhases.Candidates[p];
            if(r.Visits==0){r.Before=b.RemainingOps;s_tsPhases.Reached++;}
            r.Visits++;
            if(s_tsCancelP==p)s_tsCancelSource?.Cancel();
        }
        b.ThrowIfCancellationRequested();
    }
    private static void TsPhaseEnd(int p,int start,int phase,ref DslExecutionBudget b)
    {
        if(!s_tsPhaseOn)return;
        int used=start-b.RemainingOps;
        if(p<0)
        {
            if(phase==0)s_tsPhases.InputAndFirst+=used;
            else if(phase==1)s_tsPhases.Projection+=used;
            else s_tsPhases.Narrow+=used;
            return;
        }
        ref TsCandidateReceipt r=ref s_tsPhases.Candidates[p];
        switch(phase)
        {
            case 0:r.Qr+=used;break;
            case 1:r.Gram+=used;break;
            case 2:r.Certificate+=used;break;
            case 3:r.Bic+=used;break;
            case 4:r.Retention+=used;break;
        }
        r.After=b.RemainingOps;
    }
    private static void TsPhaseBest(int p,int best)
    {
        if(s_tsPhaseOn)s_tsPhases.Candidates[p].Best=best;
    }



    private static bool TsCertifiedDecimal(TsInterval actual,TsInterval exact)
    {
        if(!actual.Valid||!exact.Valid)return false;
        double min=exact.Lo<=0&&exact.Hi>=0?0:Math.Min(Math.Abs(exact.Lo),Math.Abs(exact.Hi));
        double tol=Math.BitDecrement(Math.Max(1e-8,1e-6*min));
        double error=Math.BitIncrement(Math.Max(Math.Abs(actual.Lo-exact.Hi),Math.Abs(actual.Hi-exact.Lo)));
        return error<=tol;
    }

    [ThreadStatic] private static bool s_tsScaleTrace;
    [ThreadStatic] private static int s_tsScaleCount,s_tsScalePolls,s_tsScaleCancelAt;
    [ThreadStatic] private static System.Threading.CancellationTokenSource? s_tsScaleCancel;
    internal static void TsBeginExactScaleTrace(System.Threading.CancellationTokenSource? cancel=null,int cancelAt=-1)
    {
        s_tsScaleTrace=true;s_tsScaleCount=s_tsScalePolls=0;s_tsScaleCancel=cancel;s_tsScaleCancelAt=cancelAt;
    }
    internal static (int Count,int Polls) TsEndExactScaleTrace()
    {
        s_tsScaleTrace=false;s_tsScaleCancel=null;return (s_tsScaleCount,s_tsScalePolls);
    }
    private static bool TsExactVarScale(scoped ReadOnlySpan<decimal> panel,scoped Span<int> bits,
        ref DslExecutionBudget budget,out int scale)
    {
        scale=0;
        if(!budget.TryConsumeOps(10L*panel.Length+12))return false;
        for(int i=0;i<panel.Length;i++)
        {
            if((i&63)==0)
            {
                if(s_tsScaleTrace)
                {
                    s_tsScaleCount=i;s_tsScalePolls++;
                    if(i==s_tsScaleCancelAt)s_tsScaleCancel?.Cancel();
                }
                budget.ThrowIfCancellationRequested();
            }
            scale=Math.Max(scale,TsWords.ScaleOf(panel[i],bits));
        }
        if(s_tsScaleTrace)s_tsScaleCount=panel.Length;
        return true;
    }

}

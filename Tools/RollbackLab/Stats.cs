// Stats.cs

using System;
using System.Collections.Generic;
using System.Linq;

namespace DFIR.RollbackLab
{
    static class Stats
    {
        public static (double z, double p, double r, int n) Wilcoxon(IReadOnlyList<double> differences)
        {
            if (differences.Any(double.IsNaN)) return (double.NaN, double.NaN, double.NaN, differences.Count);
            var d = differences.Where(x => Math.Abs(x) > 1e-12).ToList();
            int n = d.Count;
            if (n == 0) return (0, 1, 0, 0);
            var order = d.Select((x, i) => (abs: Math.Abs(x), i)).OrderBy(t => t.abs).ToList();
            var rank = new double[n];
            double tieTerm = 0;
            for (int a = 0; a < n;)
            {
                int b = a;
                while (b + 1 < n && Math.Abs(order[b + 1].abs - order[a].abs) < 1e-12) b++;
                double avg = (a + b) / 2.0 + 1;
                for (int k = a; k <= b; k++) rank[order[k].i] = avg;
                int t = b - a + 1;
                tieTerm += (double)t * t * t - t;
                a = b + 1;
            }
            double wPlus = 0;
            for (int i = 0; i < n; i++) if (d[i] > 0) wPlus += rank[i];
            double mean = n * (n + 1) / 4.0;
            double var = n * (n + 1) * (2.0 * n + 1) / 24.0 - tieTerm / 48.0;
            if (var <= 0) return (0, 1, 0, n);
            double diff = wPlus - mean;
            double z = (diff - Math.Sign(diff) * 0.5) / Math.Sqrt(var);
            double p = Math.Min(1, 2 * (1 - NormalCdf(Math.Abs(z))));
            return (z, p, z / Math.Sqrt(n), n);
        }

        public static double[] Holm(IReadOnlyList<double> p)
        {
            var idx = Enumerable.Range(0, p.Count).Where(i => !double.IsNaN(p[i])).OrderBy(i => p[i]).ToArray();
            int m = idx.Length;
            var adj = Enumerable.Repeat(double.NaN, p.Count).ToArray();
            double running = 0;
            for (int k = 0; k < m; k++)
            {
                running = Math.Max(running, Math.Min(1, (m - k) * p[idx[k]]));
                adj[idx[k]] = running;
            }
            return adj;
        }

        public static (double lo, double hi) Bootstrap<T>(IReadOnlyList<T> clusters, Func<IReadOnlyList<T>, double> statistic,
                                                         int resamples = 2000, int seed = 1)
        {
            if (clusters.Count == 0) return (double.NaN, double.NaN);
            var rng = new Random(seed);
            var values = new double[resamples];
            var sample = new T[clusters.Count];
            for (int b = 0; b < resamples; b++)
            {
                for (int i = 0; i < sample.Length; i++) sample[i] = clusters[rng.Next(clusters.Count)];
                values[b] = statistic(sample);
            }
            if (values.Any(double.IsNaN)) return (double.NaN, double.NaN);   // Sort would put NaN first and shift the quantiles
            Array.Sort(values);
            return (Quantile(values, 0.025), Quantile(values, 0.975));
        }

        static double Quantile(double[] sorted, double q)
        {
            double pos = q * (sorted.Length - 1);
            int lo = (int)Math.Floor(pos), hi = Math.Min(sorted.Length - 1, lo + 1);
            return sorted[lo] + (sorted[hi] - sorted[lo]) * (pos - lo);
        }

        public static double NormalCdf(double x)
        {
            double t = 1 / (1 + 0.3275911 * Math.Abs(x) / Math.Sqrt(2));
            double y = 1 - (((((1.061405429 * t - 1.453152027) * t) + 1.421413741) * t - 0.284496736) * t + 0.254829592) * t *
                       Math.Exp(-x * x / 2);
            return x >= 0 ? (1 + y) / 2 : (1 - y) / 2;
        }
    }
}

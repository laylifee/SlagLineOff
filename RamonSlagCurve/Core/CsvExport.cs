using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace RamonSlagCurve.Core
{
    /// <summary>
    /// 把分析结果导出成 CSV（带 BOM，Excel 直接打开不乱码）。
    /// 列与 py 版 features.csv 对齐，方便两边对照。
    /// </summary>
    public static class CsvExport
    {
        public static void Save(string path, SlagResult r)
        {
            var sb = new StringBuilder(1 << 20);

            sb.Append("t_min,R_prime_dB,R_prime_smooth_dB,dry_line_dB,ref_line_dB,spray_line_dB");
            if (r.RBands != null)
            {
                for (int k = 0; k < r.RBands.Length; k++)
                    sb.AppendFormat(CultureInfo.InvariantCulture, ",R_b{0}_dB", k + 1);
            }
            if (r.E != null)
            {
                for (int k = 0; k < r.E.Length; k++)
                    sb.AppendFormat(CultureInfo.InvariantCulture, ",E_b{0}_dB", k + 1);
            }
            sb.AppendLine();

            int n = r.Frames;
            for (int i = 0; i < n; i++)
            {
                sb.AppendFormat(CultureInfo.InvariantCulture, "{0:0.0000}", r.T[i]);
                sb.Append(',');
                sb.AppendFormat(CultureInfo.InvariantCulture, "{0:0.000}", r.RPrime[i]);
                sb.Append(',');
                sb.AppendFormat(CultureInfo.InvariantCulture, "{0:0.000}", r.RPrimeSmooth[i]);
                sb.Append(',');
                // 返干线可能不画（找不到石灰），空着
                if (r.DryLine != null && i < r.DryLine.Length)
                    sb.AppendFormat(CultureInfo.InvariantCulture, "{0:0.000}", r.DryLine[i]);
                else
                    sb.Append("");
                sb.Append(',');
                sb.AppendFormat(CultureInfo.InvariantCulture, "{0:0.000}", r.Ref);
                sb.Append(',');
                sb.AppendFormat(CultureInfo.InvariantCulture, "{0:0.000}", r.Spray);

                if (r.RBands != null)
                {
                    for (int k = 0; k < r.RBands.Length; k++)
                    {
                        sb.Append(',');
                        sb.AppendFormat(CultureInfo.InvariantCulture, "{0:0.000}", r.RBands[k][i]);
                    }
                }
                if (r.E != null)
                {
                    for (int k = 0; k < r.E.Length; k++)
                    {
                        sb.Append(',');
                        sb.AppendFormat(CultureInfo.InvariantCulture, "{0:0.00}", r.E[k][i]);
                    }
                }
                sb.AppendLine();
            }

            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
        }
    }
}

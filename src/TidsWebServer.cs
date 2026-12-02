using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace TidsTheory
{
    public class TidsWebServer
    {
        private static HttpListener listener;
        private static string csvFilePath;
        private static List<LotteryRecord> records;
        private static bool isRunning = true;
        private static int serverPort = 5050;
        private static object dataLock = new object();
        private static int cachedStreakCount = -1;
        private static string cachedStreakDate = "";
        private static int cachedStreakValue = 0;

        private static int GetCachedE65MissStreak(List<LotteryRecord> localRecs)
        {
            if (localRecs == null || localRecs.Count < 30) return 0;
            int cnt = localRecs.Count;
            string dt = localRecs[cnt - 1].Date;
            lock (dataLock)
            {
                if (cachedStreakCount == cnt && cachedStreakDate == dt)
                {
                    return cachedStreakValue;
                }
            }
            int computed = Program.ComputeE65MissStreak(localRecs, 12);
            lock (dataLock)
            {
                cachedStreakCount = cnt;
                cachedStreakDate = dt;
                cachedStreakValue = computed;
            }
            return computed;
        }

        public static void Start(string[] args, string path)
        {
            csvFilePath = path;
            Console.OutputEncoding = Encoding.UTF8;
            Console.WriteLine("=========================================================================================");
            Console.WriteLine("     ĐẠO DỊCH HUYỀN CƠ PHÁP - WEB APP SERVER ĐỊNH LƯỢNG TẬP TRUNG (TIDS QUANTUM V2.0)    ");
            Console.WriteLine("=========================================================================================");

            if (!File.Exists(csvFilePath))
            {
                Console.WriteLine("[LỖI] Không tìm thấy file dữ liệu: " + csvFilePath);
                return;
            }

            lock (dataLock)
            {
                records = Program.LoadData(csvFilePath);
            }

            // Tự động kiểm tra và cập nhật CSDL mới nhất từ GitHub khi khởi động (chống mất dữ liệu khi Render ngủ đông)
            TrySyncFromGitHubOnStartup();

            Console.WriteLine(string.Format(">> Đã nạp thành công {0} bản ghi lịch sử (2002 -> nay).", records.Count));

            string envPort = Environment.GetEnvironmentVariable("PORT");
            if (!string.IsNullOrEmpty(envPort))
            {
                int ep;
                if (int.TryParse(envPort, out ep)) serverPort = ep;
            }
            else if (args.Length > 1)
            {
                int p;
                if (int.TryParse(args[1], out p)) serverPort = p;
            }

            // Thử danh sách các tiền tố mạng (Linux/Docker/Render/Windows)
            string[] candidatePrefixes = new string[]
            {
                "http://+:" + serverPort + "/",
                "http://*:" + serverPort + "/",
                "http://0.0.0.0:" + serverPort + "/",
                "http://localhost:" + serverPort + "/",
                "http://127.0.0.1:" + serverPort + "/"
            };

            bool started = false;
            foreach (var pfx in candidatePrefixes)
            {
                try
                {
                    var testListener = new HttpListener();
                    testListener.Prefixes.Add(pfx);
                    testListener.Start();
                    listener = testListener;
                    started = true;
                    Console.WriteLine(">> [HTTP SERVER] Lắng nghe thành công với tiền tố: " + pfx);
                    break;
                }
                catch (Exception ex)
                {
                    Console.WriteLine(string.Format(">> [HTTP SERVER] Tiền tố {0} không khả dụng ({1}), thử tiếp...", pfx, ex.Message));
                }
            }

            if (!started)
            {
                try
                {
                    listener = new HttpListener();
                    listener.Prefixes.Add("http://localhost:" + serverPort + "/");
                    listener.Prefixes.Add("http://127.0.0.1:" + serverPort + "/");
                    listener.Start();
                    started = true;
                    Console.WriteLine(">> [HTTP SERVER] Lắng nghe thành công trên localhost:" + serverPort);
                }
                catch (Exception ex)
                {
                    Console.WriteLine("[LỖI] Không thể mở bất kỳ cổng/tiền tố nào cho cổng " + serverPort + ": " + ex.Message);
                    return;
                }
            }

            string appUrl = "http://localhost:" + serverPort;
            Console.WriteLine(">> WEB APP ĐANG CHẠY TẠI: " + appUrl);
            Console.WriteLine(">> Bạn có thể mở trình duyệt máy tính hoặc điện thoại cùng mạng để sử dụng.");
            Console.WriteLine(">> Nhấn phím Ctrl + C để dừng máy chủ web.");
            Console.WriteLine("=========================================================================================");

            // Tự động mở trình duyệt nếu trên Windows
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = appUrl,
                    UseShellExecute = true
                });
            }
            catch { }

            while (isRunning)
            {
                try
                {
                    var context = listener.GetContext();
                    ThreadPool.QueueUserWorkItem(new WaitCallback(ProcessRequest), context);
                }
                catch (Exception)
                {
                    if (!isRunning) break;
                }
            }
        }

        private static void ProcessRequest(object state)
        {
            var context = (HttpListenerContext)state;
            var req = context.Request;
            var res = context.Response;

            // Thiết lập Headers CORS, UTF-8 và Chống Cache triệt để cho mọi thiết bị di động
            res.Headers.Add("Access-Control-Allow-Origin", "*");
            res.Headers.Add("Access-Control-Allow-Methods", "GET, POST, OPTIONS");
            res.Headers.Add("Access-Control-Allow-Headers", "Content-Type");
            res.Headers.Add("Cache-Control", "no-cache, no-store, must-revalidate, max-age=0");
            res.Headers.Add("Pragma", "no-cache");
            res.Headers.Add("Expires", "0");
            res.ContentEncoding = Encoding.UTF8;

            if (req.HttpMethod == "OPTIONS")
            {
                res.StatusCode = 200;
                res.Close();
                return;
            }

            string rawUrl = req.RawUrl;
            string path = req.Url.AbsolutePath.ToLower();

            try
            {
                if (path == "/" || path == "/index.html")
                {
                    ServeStaticFile(res, "web/index.html", "text/html; charset=utf-8");
                }
                else if (path == "/healthz" || path == "/health" || path == "/ping")
                {
                    res.StatusCode = 200;
                    byte[] buf = Encoding.UTF8.GetBytes("OK");
                    res.ContentType = "text/plain";
                    res.OutputStream.Write(buf, 0, buf.Length);
                    res.Close();
                }
                else if (path == "/manifest.json")
                {
                    ServeStaticFile(res, "web/manifest.json", "application/json; charset=utf-8");
                }
                else if (path == "/sw.js")
                {
                    ServeStaticFile(res, "web/sw.js", "application/javascript; charset=utf-8");
                }
                else if (path == "/api/status")
                {
                    HandleApiStatus(res);
                }
                else if (path == "/api/predict")
                {
                    long budget = 500000;
                    string bStr = req.QueryString["budget"];
                    if (!string.IsNullOrEmpty(bStr))
                    {
                        string rawB = bStr.Trim().ToLowerInvariant().Replace(",", "");
                        if (rawB.EndsWith("tr") || rawB.EndsWith("m"))
                        {
                            int sLen = rawB.EndsWith("tr") ? 2 : 1;
                            double mVal;
                            if (double.TryParse(rawB.Substring(0, rawB.Length - sLen), System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out mVal))
                                budget = (long)Math.Round(mVal * 1000000.0);
                        }
                        else if (rawB.EndsWith("k"))
                        {
                            double kVal;
                            if (double.TryParse(rawB.Substring(0, rawB.Length - 1).Replace(".", ""), System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out kVal))
                                budget = (long)Math.Round(kVal * 1000.0);
                        }
                        else
                        {
                            long b;
                            if (long.TryParse(rawB.Replace(".", ""), out b))
                            {
                                if (b < 1000 && b > 0) b *= 1000;
                                budget = b;
                            }
                        }
                    }
                    string mode = Program.NormalizeAllocMode(req.QueryString["mode"]);
                    HandleApiPredict(res, budget, mode);
                }
                else if (path == "/api/history")
                {
                    int days = 15;
                    string dStr = req.QueryString["days"];
                    if (!string.IsNullOrEmpty(dStr)) int.TryParse(dStr, out days);
                    string hMode = Program.NormalizeAllocMode(req.QueryString["mode"]);
                    HandleApiHistory(res, days, hMode);
                }
                else if (path == "/api/strategy-guide")
                {
                    HandleApiStrategyGuide(res);
                }
                else if (path == "/api/parse-result" && req.HttpMethod == "POST")
                {
                    HandleApiParseResult(req, res);
                }
                else if (path == "/api/save-result" && req.HttpMethod == "POST")
                {
                    HandleApiSaveResult(req, res);
                }
                else
                {
                    // Thử tìm file tĩnh trong web/
                    string relPath = req.Url.AbsolutePath.TrimStart('/');
                    string filePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "web", relPath);
                    if (!File.Exists(filePath))
                    {
                        filePath = Path.Combine(Directory.GetCurrentDirectory(), "web", relPath);
                    }
                    if (File.Exists(filePath))
                    {
                        string mime = "text/plain";
                        if (filePath.EndsWith(".html")) mime = "text/html";
                        else if (filePath.EndsWith(".js")) mime = "application/javascript";
                        else if (filePath.EndsWith(".css")) mime = "text/css";
                        else if (filePath.EndsWith(".json")) mime = "application/json";
                        else if (filePath.EndsWith(".png")) mime = "image/png";
                        ServeStaticFile(res, filePath, mime);
                    }
                    else
                    {
                        res.StatusCode = 404;
                        byte[] buf = Encoding.UTF8.GetBytes("{\"error\": \"Not Found\"}");
                        res.ContentType = "application/json";
                        res.OutputStream.Write(buf, 0, buf.Length);
                        res.Close();
                    }
                }
            }
            catch (Exception ex)
            {
                try
                {
                    res.StatusCode = 500;
                    byte[] buf = Encoding.UTF8.GetBytes("{\"error\": \"" + EscapeJson(ex.Message) + "\"}");
                    res.ContentType = "application/json";
                    res.OutputStream.Write(buf, 0, buf.Length);
                    res.Close();
                }
                catch { }
            }
        }

        private static void ServeStaticFile(HttpListenerResponse res, string filePath, string contentType)
        {
            string fullPath = Path.Combine(Directory.GetCurrentDirectory(), filePath);
            if (!File.Exists(fullPath))
            {
                fullPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, filePath);
            }
            if (!File.Exists(fullPath))
            {
                res.StatusCode = 404;
                byte[] buf = Encoding.UTF8.GetBytes("File not found: " + filePath);
                res.OutputStream.Write(buf, 0, buf.Length);
                res.Close();
                return;
            }

            byte[] bytes = File.ReadAllBytes(fullPath);
            res.ContentType = contentType;
            res.ContentLength64 = bytes.Length;
            res.OutputStream.Write(bytes, 0, bytes.Length);
            res.Close();
        }

        private static void HandleApiStatus(HttpListenerResponse res)
        {
            List<LotteryRecord> localRecs;
            lock (dataLock)
            {
                localRecs = records;
            }

            var last = localRecs[localRecs.Count - 1];
            var marginal1D = Program.Compute1DMarginals(localRecs);
            var deEnergies = Program.ComputeUnifiedPotentials2D(localRecs, marginal1D);
            var lotto1D = Program.Compute1DLottoMarginals(localRecs);
            double[,] W;
            var lottoEnergies = Program.ComputeUnifiedLottoPotentials(localRecs, lotto1D, out W);
            var qci = Program.ComputeQCI(localRecs, lottoEnergies, deEnergies, lotto1D, marginal1D);
            var regime = Program.DetectMarketRegime(localRecs, deEnergies, W, marginal1D);

            var sb = new StringBuilder();
            sb.Append("{");
            sb.AppendFormat("\"totalRecords\": {0},", localRecs.Count);
            sb.AppendFormat("\"latestDate\": \"{0}\",", last.Date);
            sb.AppendFormat("\"latestDayOfWeek\": \"{0}\",", EscapeJson(last.DayOfWeek));
            sb.AppendFormat("\"latestGdb\": \"{0}\",", last.Gdb);
            sb.AppendFormat("\"latestDe\": {0},", last.De);
            sb.AppendFormat(System.Globalization.CultureInfo.InvariantCulture, "\"qciScore\": {0:F1},", qci.Score);
            sb.AppendFormat("\"qciZone\": \"{0}\",", EscapeJson(qci.Zone));
            sb.AppendFormat("\"actionRecommendation\": \"{0}\",", EscapeJson(qci.ActionRecommendation));
            sb.AppendFormat("\"regimeName\": \"{0}\",", EscapeJson(regime.RegimeName));
            sb.AppendFormat("\"regimeSymbol\": \"{0}\",", EscapeJson(regime.RegimeSymbol));
            sb.AppendFormat(System.Globalization.CultureInfo.InvariantCulture, "\"regimeEntropy\": {0:F3},", regime.EntropyH);
            sb.AppendFormat(System.Globalization.CultureInfo.InvariantCulture, "\"regimeGamma\": {0:F3},", regime.SpectralGapGamma);
            sb.AppendFormat(System.Globalization.CultureInfo.InvariantCulture, "\"regimeZ\": {0:F2},", regime.ZMacro);
            sb.AppendFormat("\"regimeCompressedFactor\": \"{0}\",", EscapeJson(regime.CompressedFactor));
            sb.AppendFormat(System.Globalization.CultureInfo.InvariantCulture, "\"regimeMomentum\": {0:F1},", regime.MomentumMRoll * 100);
            sb.AppendFormat(System.Globalization.CultureInfo.InvariantCulture, "\"kellyMultiplier\": {0:F2}", regime.KellyMultiplier);
            sb.Append("}");

            byte[] buf = Encoding.UTF8.GetBytes(sb.ToString());
            res.ContentType = "application/json; charset=utf-8";
            res.OutputStream.Write(buf, 0, buf.Length);
            res.Close();
        }

        private static void HandleApiPredict(HttpListenerResponse res, long budget, string mode = "classic")
        {
            List<LotteryRecord> localRecs;
            lock (dataLock)
            {
                localRecs = records;
            }

            int n = localRecs.Count;
            var last = localRecs[n - 1];
            var marginal1D = Program.Compute1DMarginals(localRecs);
            var deEnergies = Program.ComputeUnifiedPotentials2D(localRecs, marginal1D);
            var lotto1D = Program.Compute1DLottoMarginals(localRecs);
            double[,] W;
            var lottoEnergies = Program.ComputeUnifiedLottoPotentials(localRecs, lotto1D, out W);
            var qci = Program.ComputeQCI(localRecs, lottoEnergies, deEnergies, lotto1D, marginal1D);
            var regime = Program.DetectMarketRegime(localRecs, deEnergies, W, marginal1D);

            var top4Lo = Program.SelectTop4LoAdaptive(localRecs, lottoEnergies);
            int btLo = top4Lo[0];
            int stLo = top4Lo[1];
            int tuThu3 = top4Lo[2];
            int tuThu4 = top4Lo[3];

            // Cấu trúc Đề theo Thang 65% (TIDS 65% Decimation Pyramid) & Tích hợp Z5 Quotient Engine (E42 ⊂ E65)
            var bsmEnergies = Program.ComputeBsmBasketPotentials2D(localRecs, marginal1D, regime);
            var z5Pred = Program.ComputeZ5Predictions(localRecs, deEnergies, bsmEnergies, regime);
            int e1 = bsmEnergies[0].State;
            var e2 = bsmEnergies.Take(2).Select(x => x.State).OrderBy(x => x).ToList();
            var e4 = bsmEnergies.Take(4).Select(x => x.State).OrderBy(x => x).ToList();
            var e65 = z5Pred.Dan65_Coupled.OrderBy(x => x).ToList();
            var e42 = z5Pred.Dan42_Block.OrderBy(x => x).ToList();
            var e65Rim = e65.Where(x => !e42.Contains(x)).OrderBy(x => x).ToList();
            var sub27 = bsmEnergies.Where(e => e42.Contains(e.State)).ToList();
            var e27 = Program.SelectFactorNeutralDeSet(sub27, 27).OrderBy(x => x).ToList();
            var sub18 = bsmEnergies.Where(e => e27.Contains(e.State)).ToList();
            var e18 = Program.SelectFactorNeutralDeSet(sub18, 18).OrderBy(x => x).ToList();
            var bsmCoiling = Program.ExtractBsmCoilingCluster(bsmEnergies, regime, 10).OrderBy(x => x).ToList();

            // Tương thích ngược cho các phiên bản cũ
            var e50 = e42;
            var e25 = e27;
            var e9 = e18.Take(9).OrderBy(x => x).ToList();

            // 3D Cascade đồng bộ (Dual-Mode 5 Pha + CRT Z5∩Z3)
            var cascade3D = Program.ComputeDan3DCascade(localRecs, e65, deEnergies, regime, z5Pred);
            string bt3D = cascade3D.BachThu3D;
            var dan3D_12 = cascade3D.Dan12.OrderBy(x => x).ToList();
            var dan3D_27 = cascade3D.Dan27.OrderBy(x => x).ToList();

            // PHÂN BỔ VỐN ĐỒNG BỘ TỪ ENGINE (Tam Tài / Khiên Hòa 100% + 3D/4D / Giao Thức 3 Đèn S4)
            int e65MissStreak = GetCachedE65MissStreak(localRecs);
            var plan = Program.ComputePortfolioAllocation(budget, mode, regime.Regime, e65Rim.Count, e65MissStreak);
            budget = plan.Budget;
            mode = plan.Mode;

            long cost27_3D = plan.Cost27_3D;
            long cost81_4D = plan.Cost81_4D;
            long costDonBay = plan.CostDonBay;

            long costXien = plan.CostXien2Stl;
            long costE1 = 0;
            long costE4 = plan.CostE4;
            long costE18 = plan.CostE18;

            int stPts1 = plan.StPts1;
            int stPts2 = plan.StPts2;
            int lotPts = plan.LotPts;
            int stPts = Math.Max(stPts1, stPts2);
            long costStLo = plan.CostStLo;
            long costLotLo = plan.CostLotLo;
            long costLotto = plan.CostLotto;

            long c42 = plan.C42;
            long c65 = plan.C65;
            long costE42 = plan.CostE42;
            long costE65 = plan.CostE65;
            long c27 = plan.C27;
            long costE27 = plan.CostE27;
            long costDeTotal = plan.CostDe;

            // Gán tương thích cho các client cũ
            long c50 = c42;
            long costE50 = costE42;
            long c25 = c27;
            long costE25 = costE27;
            long c18 = plan.C18;
            long c9 = 0;
            long costE9 = 0;
            long c4 = plan.C4;
            long c1 = 0;

            long cost3D_12 = plan.Cost3D_12;
            long cost4D_small = plan.Cost4D_small;
            long c3D_base = plan.Unit3D_12;
            long c3D_bt = plan.Unit3D_12;
            long cost3D = cost27_3D + cost3D_12;

            long actualTotal = plan.TotalAllocated;

            var tamThuLoList = new List<int> { btLo, stLo, tuThu3 }.OrderBy(x => x).ToList();
            var tuThuLoList = new List<int> { btLo, stLo, tuThu3, tuThu4 }.OrderBy(x => x).ToList();

            // 3 Cặp Xiên 2 Tam Thủ (Sắp xếp tăng dần)
            var xien2List = new List<string> {
                string.Format("{0}-{1}", tamThuLoList[0].ToString("D2"), tamThuLoList[1].ToString("D2")),
                string.Format("{0}-{1}", tamThuLoList[0].ToString("D2"), tamThuLoList[2].ToString("D2")),
                string.Format("{0}-{1}", tamThuLoList[1].ToString("D2"), tamThuLoList[2].ToString("D2"))
            };

            // 1 Bộ Xiên 3 Tam Thủ
            var xien3List = new List<string> {
                string.Format("{0}-{1}-{2}", tamThuLoList[0].ToString("D2"), tamThuLoList[1].ToString("D2"), tamThuLoList[2].ToString("D2"))
            };

            string xien4 = string.Join("-", tuThuLoList.Select(x => x.ToString("D2")));

            // 4 CÀNG (4D): Quantum TIDS (Regime-Adaptive 5 Pha + CRT Z5∩Z3 + Lưới Đại Số Mod 2, 3, 5 - Sắp xếp tăng dần)
            string bt4D;
            List<string> dan4D_4;
            List<string> dan4D_16;
            List<string> dan4D_36;
            List<string> dan4D_81;
            Program.Compute4D_QuantumOptimal(localRecs, out bt4D, out dan4D_4, out dan4D_16, out dan4D_36, out dan4D_81, regime, z5Pred, deEnergies);
            dan4D_4 = dan4D_4.OrderBy(x => x).ToList();
            dan4D_16 = dan4D_16.OrderBy(x => x).ToList();
            dan4D_36 = dan4D_36.OrderBy(x => x).ToList();
            dan4D_81 = dan4D_81.OrderBy(x => x).ToList();

            // XÂY DỰNG DANH SÁCH 24 HẠNG MỤC CHUẨN LỆNH SHEET (SẮP XẾP TĂNG DẦN TRIỆT ĐỂ)
            var sheetRows = new List<string>();
            Action<int, string, string, int, string, string, long, long, string> addRow = (stt, axis, cat, qty, nums, unit, rate, total, note) =>
            {
                var rowSb = new StringBuilder();
                rowSb.Append("{");
                rowSb.AppendFormat("\"stt\": {0},", stt);
                rowSb.AppendFormat("\"axis\": \"{0}\",", EscapeJson(axis));
                rowSb.AppendFormat("\"category\": \"{0}\",", EscapeJson(cat));
                rowSb.AppendFormat("\"quantity\": {0},", qty);
                rowSb.AppendFormat("\"numbers\": \"{0}\",", EscapeJson(nums));
                rowSb.AppendFormat("\"unit\": \"{0}\",", EscapeJson(unit));
                rowSb.AppendFormat("\"betPerUnit\": {0},", rate);
                rowSb.AppendFormat("\"totalBet\": {0},", total);
                rowSb.AppendFormat("\"note\": \"{0}\"", EscapeJson(note));
                rowSb.Append("}");
                sheetRows.Add(rowSb.ToString());
            };

            addRow(1, "Trục 1: Địa Lợi (+EV)", "Song Thủ Lô (STL)", 2, string.Join(", ", new List<int> { btLo, stLo }.OrderBy(x => x).Select(x => x.ToString("D2"))), "Điểm/số", stPts1, costStLo, (costStLo > 0 ? string.Format("Động cơ +EV: Con 1 ({0}đ), Con 2 ({1}đ) | 27k→96k", stPts1, stPts2) : "Tắt để dồn vốn Khiên Hòa 100% + Săn 3D/4D"));
            addRow(2, "Trục 1: Địa Lợi (+EV)", "Bạch Thủ Lô (BTL)", 1, btLo.ToString("D2"), "Điểm/số", 0, 0, "Đã nằm trong cặp Song Thủ Lô (Vốn = 0 đ)");
            addRow(3, "Trục 2: Nhân Hòa (Hộ thân)", "Lô Lót Tam Thủ", 1, tuThu3.ToString("D2"), "Điểm/số", lotPts, costLotLo, (costLotLo > 0 ? string.Format("Lót bảo hiểm danh mục ({0} điểm)", lotPts) : "Tắt để dồn vốn Khiên Hòa 100% (Vốn = 0 đ)"));
            addRow(4, "Trục 2: Nhân Hòa (Hộ thân)", "Trọn Bộ Tam Thủ Lô", 3, string.Join(", ", tamThuLoList.Select(x => x.ToString("D2"))), "Điểm/số", 0, 0, "Hệ 3 số bảo vệ (Đã phân bổ ở STL + Lót)");
            addRow(5, "Trục 1: Địa Lợi (+EV)", "Cặp Xiên 2 Song Thủ", 1, string.Format("({0}-{1})", Math.Min(btLo, stLo).ToString("D2"), Math.Max(btLo, stLo).ToString("D2")), "VNĐ/vé", costXien, costXien, (costXien > 0 ? string.Format("Nhặt lẻ +EV Xiên 2 STL ({0:N0} đ)", costXien) : "Dự phòng (Vốn = 0 đ)"));
            addRow(6, "Trục 1: Địa Lợi (+EV)", "Bộ 3 Cặp Xiên 2 Tam Thủ", 3, string.Join(", ", xien2List.Select(x => "(" + x + ")")), "VNĐ/vé", 0, 0, "Xiên quay dự phòng (Vốn = 0 đ)");
            addRow(7, "Trục 3: Thiên Thời (Đột biến)", "Bộ 1 Xiên 3 Tam Thủ", 1, string.Join(", ", xien3List.Select(x => "(" + x + ")")), "VNĐ/vé", 0, 0, "Xiên 3 Tam Thủ (Vốn = 0 đ)");
            addRow(8, "Trục 2: Nhân Hòa (Hộ thân)", "Tứ Thủ Lô Dự Phòng (4s)", 4, string.Join(", ", tuThuLoList.Select(x => x.ToString("D2"))), "Điểm/số", 0, 0, "Mở rộng số lót thứ 2 (Vốn = 0 đ)");
            addRow(9, "Trục 2: Nhân Hòa (Hộ thân)", "Dàn Chân Kiềng (E42)", 42, string.Join(", ", e42.Select(x => x.ToString("D2"))), "VNĐ/số", c42, costE42, string.Format("Lõi 42 số thang 65% ({0:N0} đ/số)", c42));
            addRow(10, "Trục 2: Nhân Hòa (Hộ thân)", "Huyền Thiên Giáp (E65)", 65, string.Join(", ", e65.Select(x => x.ToString("D2"))), "VNĐ/số", c65, costE65, string.Format("Vỏ bọc {0} số biên [{1}] ({2:N0} đ/số)", e65Rim.Count, string.Join(", ", e65Rim.Select(x => x.ToString("D2"))), c65));
            addRow(11, "Trục 2: Nhân Hòa (Hộ thân)", string.Format("Quy Nguyên Trận [{0}]", regime.CompressedFactor), bsmCoiling.Count, string.Join(", ", bsmCoiling.Select(x => x.ToString("D2"))), "VNĐ/số", 0, 0, "Dự phòng săn điểm nổ vĩ mô (Vốn = 0 đ)");
            addRow(12, "Trục 2: Nhân Hòa (Hộ thân)", "Dàn Tấn Công (E27)", 27, string.Join(", ", e27.Select(x => x.ToString("D2"))), "VNĐ/số", c27, costE27, (costE27 > 0 ? string.Format("Cược thêm 12 số đột phá ({0:N0} đ/số)", c27) : "Dự phòng (Vốn = 0 đ)"));
            addRow(13, "Trục 2: Nhân Hòa (Hộ thân)", "Dàn Gối Đầu (E18)", 18, string.Join(", ", e18.Select(x => x.ToString("D2"))), "VNĐ/số", c18, costE18, (costE18 > 0 ? string.Format("Cửu Cung +EV 13.8% ROI ({0:N0} đ/số)", c18) : "Dự phòng (Vốn = 0 đ)"));
            addRow(14, "Trục 2: Nhân Hòa (Hộ thân)", "Tứ Tượng Hội Tụ (E4)", 4, string.Join(", ", e4.Select(x => x.ToString("D2"))), "VNĐ/số", c4, costE4, (costE4 > 0 ? string.Format("Tứ Tượng +EV 24.0% ROI ({0:N0} đ/số)", c4) : "Dự phòng (Vốn = 0 đ)"));
            addRow(15, "Trục 2: Nhân Hòa (Hộ thân)", "Thái Cực Nhất Điểm (E1)", 1, e1.ToString("D2"), "VNĐ/số", 0, 0, "Đã cắt bỏ theo nguyên tắc tinh gọn (Vốn = 0 đ)");
            addRow(16, "Trục 2: Nhân Hòa (Hộ thân)", "Lưỡng Nghi Đồng Quy (E2)", 2, string.Join(", ", e2.Select(x => x.ToString("D2"))), "VNĐ/số", 0, 0, "Đã nằm trong Tứ thủ E4 (Vốn = 0 đ)");
            addRow(17, "Trục 3: Thiên Thời (Đột biến)", "Dàn 3 Càng Tinh Tuyển 12 số (3D)", 12, string.Join(", ", dan3D_12), "VNĐ/vé", plan.Unit3D_12, cost3D_12, (cost3D_12 > 0 ? string.Format("Bổ sung săn 3D tinh tuyển ({0:N0} đ/vé)", plan.Unit3D_12) : "Tắt/Dự phòng (Vốn = 0 đ)"));
            addRow(18, "Trục 3: Thiên Thời (Đột biến)", "Bạch Thủ 3 Càng (3D)", 1, bt3D, "VNĐ/vé", 0, 0, "Đã gộp vốn vào Dàn 27 số (Vốn = 0 đ)");
            addRow(19, "Trục 3: Thiên Thời (Đột biến)", "Dàn 3 Càng Phổ 27 số (3D)", 27, string.Join(", ", dan3D_27), "VNĐ/vé", plan.Unit3D_27, cost27_3D, (cost27_3D > 0 ? string.Format("Trụ cột đòn bẩy 3D ăn 1:960 ({0:N0} đ/vé)", plan.Unit3D_27) : "Không đủ dư vốn cho 27s 3D (Vốn = 0 đ)"));
            addRow(20, "Trục 3: Thiên Thời (Đột biến)", "Bạch Thủ 4 Càng (4D)", 1, bt4D, "VNĐ/vé", 0, 0, "Dự phòng siêu đòn bẩy ăn 1:8,880 (Vốn = 0 đ)");
            addRow(21, "Trục 3: Thiên Thời (Đột biến)", "Tứ Thủ 4 Càng (4D)", 4, string.Join(", ", dan4D_4), "VNĐ/vé", plan.Unit4D_4, plan.Cost4D_4, (plan.Cost4D_4 > 0 ? string.Format("4D Tứ Thủ tinh hoa ({0:N0} đ/vé)", plan.Unit4D_4) : "Dự phòng siêu đòn bẩy (Vốn = 0 đ)"));
            addRow(22, "Trục 3: Thiên Thời (Đột biến)", "Dàn 4 Càng Tinh Tuyển 16 số (4D)", 16, string.Join(", ", dan4D_16), "VNĐ/vé", plan.Unit4D_16, plan.Cost4D_16, (plan.Cost4D_16 > 0 ? string.Format("4D Trọng tâm 16s ({0:N0} đ/vé)", plan.Unit4D_16) : "Dự phòng (Vốn = 0 đ)"));
            addRow(23, "Trục 3: Thiên Thời (Đột biến)", "Dàn 4 Càng Tối Ưu ROI 36 số (4D)", 36, string.Join(", ", dan4D_36), "VNĐ/vé", plan.Unit4D_36, plan.Cost4D_36, (plan.Cost4D_36 > 0 ? string.Format("4D Cân bằng 36s ({0:N0} đ/vé)", plan.Unit4D_36) : "Dự phòng (Vốn = 0 đ)"));
            addRow(24, "Trục 3: Thiên Thời (Đột biến)", "Dàn 4 Càng Mở Rộng 81 số (4D)", 81, string.Join(", ", dan4D_81), "VNĐ/vé", plan.Unit4D_81, cost81_4D, (cost81_4D > 0 ? string.Format("Trụ cột siêu đòn bẩy 4D ăn 1:8,880 ({0:N0} đ/vé)", plan.Unit4D_81) : "Tắt 81s 4D ở pha Chaos / vốn nhỏ (Vốn = 0 đ)"));

            // Xây dựng chuỗi Copy Zalo / Tin nhắn (Tất cả dàn đều sắp xếp tăng dần)
            var copyZaloSb = new StringBuilder();
            copyZaloSb.AppendLine(string.Format("--- ĐẠO DỊCH HUYỀN CƠ PHÁP | {0} (VỐN {1:N0} Đ) ---", plan.ModeLabel.ToUpper(), budget));
            copyZaloSb.AppendLine(string.Format("🟢 Thiên Cơ Độ: {0:F1}% | Khí: {1} | Thực chi: {2:N0} đ", qci.Score, regime.RegimeName, actualTotal));
            if (costLotto > 0)
                copyZaloSb.AppendLine(string.Format("1. Tam Thủ Lô (27k→96k): {0:D2} ({1}đ), {2:D2} ({3}đ) | Lót {4:D2} ({5}đ)", btLo, stPts1, stLo, stPts2, tuThu3, lotPts));
            else
                copyZaloSb.AppendLine("1. Tam Thủ Lô: [Tắt để dồn 100% Khiên Hòa E65 + Săn 3D/4D]");
            copyZaloSb.AppendLine("2. Đề 2D (Trần E65 | 1k→96k):");
            copyZaloSb.AppendLine(string.Format("   • Lõi E42 x {0:N0}k (Ăn {1:N0}k): {2}", c42 / 1000, (c42 * 96) / 1000, string.Join(", ", e42.Select(x => x.ToString("D2")))));
            copyZaloSb.AppendLine(string.Format("   • Vỏ E65 ({0}s biên) x {1:N0}k (Ăn {2:N0}k): {3}", e65Rim.Count, c65 / 1000, (c65 * 96) / 1000, string.Join(", ", e65Rim.Select(x => x.ToString("D2")))));
            if (costE27 > 0)
                copyZaloSb.AppendLine(string.Format("   • Tấn Công E27 +{0:N0}k: {1}", c27 / 1000, string.Join(", ", e27.Select(x => x.ToString("D2")))));
            if (costE18 > 0)
                copyZaloSb.AppendLine(string.Format("   • Cửu Cung E18 x {0:N0}k: {1}", c18 / 1000, string.Join(", ", e18.Select(x => x.ToString("D2")))));
            if (costE4 > 0)
                copyZaloSb.AppendLine(string.Format("   • Tứ Tượng E4 x {0:N0}k: {1}", c4 / 1000, string.Join(", ", e4.Select(x => x.ToString("D2")))));
            if (costXien > 0)
                copyZaloSb.AppendLine(string.Format("   • Xiên 2 STL ({0:D2}-{1:D2}): {2:N0}k", btLo, stLo, costXien / 1000));
            copyZaloSb.AppendLine("3. Đòn Bẩy Săn 3D & 4D:");
            if (cost27_3D > 0) copyZaloSb.AppendLine(string.Format("   • 27s 3D x {0:N0}k (Ăn {1:N0}k)", plan.Unit3D_27 / 1000, (plan.Unit3D_27 / 1000) * 960));
            if (cost3D_12 > 0) copyZaloSb.AppendLine(string.Format("   • 12s 3D Tinh Tuyển x {0:N0}k", plan.Unit3D_12 / 1000));
            if (cost81_4D > 0) copyZaloSb.AppendLine(string.Format("   • 81s 4D x {0:N0}k (Ăn {1:N0}k)", plan.Unit4D_81 / 1000, (plan.Unit4D_81 / 1000) * 8880));
            if (plan.Cost4D_36 > 0) copyZaloSb.AppendLine(string.Format("   • 36s 4D x {0:N0}k", plan.Unit4D_36 / 1000));
            if (plan.Cost4D_16 > 0) copyZaloSb.AppendLine(string.Format("   • 16s 4D x {0:N0}k", plan.Unit4D_16 / 1000));
            if (plan.Cost4D_4 > 0) copyZaloSb.AppendLine(string.Format("   • 4s 4D x {0:N0}k", plan.Unit4D_4 / 1000));
            copyZaloSb.AppendLine(string.Format("[{0}]", plan.ShieldLabel));
            copyZaloSb.AppendLine("--------------------------------------------------");

            // Xây dựng JSON
            var sb = new StringBuilder();
            sb.Append("{");
            sb.AppendFormat("\"mode\": \"{0}\",", EscapeJson(mode));
            sb.AppendFormat("\"modeLabel\": \"{0}\",", EscapeJson(plan.ModeLabel));
            sb.AppendFormat("\"shieldLabel\": \"{0}\",", EscapeJson(plan.ShieldLabel));
            sb.AppendFormat("\"alertLevel\": \"{0}\",", EscapeJson(plan.AlertLevel));
            sb.AppendFormat("\"e65MissStreak\": {0},", plan.E65MissStreak);
            sb.AppendFormat("\"budget\": {0},", budget);
            sb.AppendFormat("\"actualTotal\": {0},", actualTotal);
            sb.AppendFormat("\"btLo\": {0},", btLo);
            sb.AppendFormat("\"stLo\": {0},", stLo);
            sb.AppendFormat("\"tamThuLo\": [{0}, {1}, {2}],", tamThuLoList[0], tamThuLoList[1], tamThuLoList[2]);
            sb.AppendFormat("\"tuThuLo\": [{0}, {1}, {2}, {3}],", tuThuLoList[0], tuThuLoList[1], tuThuLoList[2], tuThuLoList[3]);
            sb.AppendFormat("\"stPts\": {0},", stPts);
            sb.AppendFormat("\"stPts1\": {0},", stPts1);
            sb.AppendFormat("\"stPts2\": {0},", stPts2);
            sb.AppendFormat("\"lotPts\": {0},", lotPts);
            sb.AppendFormat("\"costStLo\": {0},", costStLo);
            sb.AppendFormat("\"costLotLo\": {0},", costLotLo);
            sb.AppendFormat("\"costXien\": {0},", costXien);
            sb.AppendFormat("\"cost27_3D\": {0},", cost27_3D);
            sb.AppendFormat("\"cost81_4D\": {0},", cost81_4D);
            sb.AppendFormat("\"cost3D_12\": {0},", cost3D_12);
            sb.AppendFormat("\"cost4D_small\": {0},", cost4D_small);
            sb.AppendFormat("\"dan3D_27\": [{0}],", string.Join(",", dan3D_27.Select(x => "\"" + x + "\"")));

            sb.AppendFormat("\"e1\": {0},", e1);
            sb.AppendFormat("\"e2\": [{0}],", string.Join(",", e2));
            sb.AppendFormat("\"e4\": [{0}],", string.Join(",", e4));
            sb.AppendFormat("\"e18\": [{0}],", string.Join(",", e18));
            sb.AppendFormat("\"e27\": [{0}],", string.Join(",", e27));
            sb.AppendFormat("\"e42\": [{0}],", string.Join(",", e42));
            sb.AppendFormat("\"e65\": [{0}],", string.Join(",", e65));
            sb.AppendFormat("\"e65Rim\": [{0}],", string.Join(",", e65Rim));
            sb.AppendFormat("\"bsmCoiling\": [{0}],", string.Join(",", bsmCoiling));

            // Tương thích ngược
            sb.AppendFormat("\"e9\": [{0}],", string.Join(",", e9));
            sb.AppendFormat("\"e25\": [{0}],", string.Join(",", e25));
            sb.AppendFormat("\"e50\": [{0}],", string.Join(",", e50));

            sb.AppendFormat("\"c65\": {0},", c65);
            sb.AppendFormat("\"c42\": {0},", c42);
            sb.AppendFormat("\"c27\": {0},", c27);
            sb.AppendFormat("\"c18\": {0},", c18);
            sb.AppendFormat("\"c4\": {0},", c4);
            sb.AppendFormat("\"c1\": {0},", c1);

            // Tương thích ngược
            sb.AppendFormat("\"c50\": {0},", c50);
            sb.AppendFormat("\"c25\": {0},", c25);
            sb.AppendFormat("\"c9\": {0},", c9);

            sb.AppendFormat("\"costE65\": {0},", costE65);
            sb.AppendFormat("\"costE42\": {0},", costE42);
            sb.AppendFormat("\"costE27\": {0},", costE27);
            sb.AppendFormat("\"costE18\": {0},", costE18);
            sb.AppendFormat("\"costE50\": {0},", costE50);
            sb.AppendFormat("\"costE9\": {0},", costE9);
            sb.AppendFormat("\"costE4\": {0},", costE4);
            sb.AppendFormat("\"costE1\": {0},", costE1);

            sb.AppendFormat("\"regimeCompressedFactor\": \"{0}\",", EscapeJson(regime.CompressedFactor));
            sb.AppendFormat(System.Globalization.CultureInfo.InvariantCulture, "\"regimeZ\": {0:F2},", regime.ZMacro);
            sb.AppendFormat("\"regimeName\": \"{0}\",", EscapeJson(regime.RegimeName));

            sb.AppendFormat("\"bt3D\": \"{0}\",", bt3D);
            sb.AppendFormat("\"dan3D_12\": [{0}],", string.Join(",", dan3D_12.Select(x => "\"" + x + "\"")));
            sb.AppendFormat("\"cost3D\": {0},", cost3D);
            sb.AppendFormat("\"c3D_bt\": {0},", c3D_bt);
            sb.AppendFormat("\"c3D_base\": {0},", c3D_base);
            sb.AppendFormat("\"unit3D_27\": {0},", plan.Unit3D_27);
            sb.AppendFormat("\"unit3D_12\": {0},", plan.Unit3D_12);
            sb.AppendFormat("\"unit4D_81\": {0},", plan.Unit4D_81);
            sb.AppendFormat("\"unit4D_36\": {0},", plan.Unit4D_36);
            sb.AppendFormat("\"unit4D_16\": {0},", plan.Unit4D_16);
            sb.AppendFormat("\"unit4D_4\": {0},", plan.Unit4D_4);
            sb.AppendFormat("\"cost4D_36\": {0},", plan.Cost4D_36);
            sb.AppendFormat("\"cost4D_16\": {0},", plan.Cost4D_16);
            sb.AppendFormat("\"cost4D_4\": {0},", plan.Cost4D_4);
            sb.AppendFormat("\"cost3D4DTotal\": {0},", plan.Cost3D4DTotal);

            sb.AppendFormat("\"bt4D\": \"{0}\",", bt4D);
            sb.AppendFormat("\"dan4D_4\": [{0}],", string.Join(",", dan4D_4.Select(x => "\"" + x + "\"")));
            sb.AppendFormat("\"dan4D_16\": [{0}],", string.Join(",", dan4D_16.Select(x => "\"" + x + "\"")));
            sb.AppendFormat("\"dan4D_36\": [{0}],", string.Join(",", dan4D_36.Select(x => "\"" + x + "\"")));
            sb.AppendFormat("\"dan4D_81\": [{0}],", string.Join(",", dan4D_81.Select(x => "\"" + x + "\"")));

            sb.AppendFormat("\"copyZaloText\": \"{0}\",", EscapeJson(copyZaloSb.ToString()));
            sb.AppendFormat("\"sheetItems\": [{0}]", string.Join(",", sheetRows));
            sb.Append("}");

            byte[] buf = Encoding.UTF8.GetBytes(sb.ToString());
            res.ContentType = "application/json; charset=utf-8";
            res.OutputStream.Write(buf, 0, buf.Length);
            res.Close();
        }

        private static void HandleApiStrategyGuide(HttpListenerResponse res)
        {
            List<LotteryRecord> localRecs;
            lock (dataLock)
            {
                localRecs = records;
            }

            int n = localRecs.Count;
            var last = localRecs[n - 1];
            var m1 = Program.Compute1DMarginals(localRecs);
            var l1 = Program.Compute1DLottoMarginals(localRecs);
            double[,] W;
            var lE = Program.ComputeUnifiedLottoPotentials(localRecs, l1, out W);
            var dE = Program.ComputeUnifiedPotentials2D(localRecs, m1);
            var qci = Program.ComputeQCI(localRecs, lE, dE, l1, m1);
            var regime = Program.DetectMarketRegime(localRecs, dE, W, m1);
            int e65Miss = GetCachedE65MissStreak(localRecs);

            string alertLevel = "GREEN";
            string headline = "🟢 ĐÈN XANH: Thị trường thuận — Chạy Giao thức S2-Balanced hoặc Khiên 3D/4D";
            string detail = "E65 chưa chạm chuỗi trượt nguy hiểm. Duy trì Khiên E65 làm nền giữ dòng tiền (71,0%–74,7% hòa) + phân bổ phần dư 50% STL/E18 & 50% 3D/4D.";

            if (e65Miss >= 3)
            {
                alertLevel = "RED";
                headline = string.Format("🔴 ĐÈN ĐỎ (k = {0}): Cảnh báo chuỗi âm E65 — BỎ 100% 3D/4D!", e65Miss);
                detail = "Xác suất 3D/4D ở k>=3-4 xuống rất thấp (0/16 nổ tại k=4+ trên 1.500 kỳ), trong khi E65/E42/Tam Thủ bật hồi mạnh (75%–100%). Chọn (1) Chuyển Hòa Kép S4 (42% E42 + 54% STL = 100% hòa) hoặc (2) Tạm dừng chơi (0đ) chờ E65 nổ lại.";
            }
            else if (e65Miss == 2 || (regime.Regime == MarketRegimeType.Coiling && e65Miss >= 1))
            {
                alertLevel = "YELLOW";
                headline = string.Format("🟡 ĐÈN VÀNG ({0} | k = {1}): Chuyển Khiên Chéo E65 + STL, KHÓA 4D!", regime.RegimeName, e65Miss);
                detail = "Pha Coiling hoặc k=2 có rủi ro kéo chuỗi dài. Khóa 4D (0/103 ở Coiling), kích hoạt Song Thủ Lô kèm E65 (phủ kép 85,5% - tối đa chuỗi trượt kép chỉ 3 ngày suốt 4 năm).";
            }
            else if (regime.Regime == MarketRegimeType.Coiling || regime.Regime == MarketRegimeType.Chaos)
            {
                detail += " Lưu ý: Pha hiện tại (" + regime.RegimeName + ") tự động KHÓA 4D để bảo toàn phần dư sang 3D/STL.";
            }

            var sb = new StringBuilder();
            sb.Append("{");
            sb.AppendFormat("\"latestDate\": \"{0}\",", last.Date);
            sb.AppendFormat("\"latestDayOfWeek\": \"{0}\",", EscapeJson(last.DayOfWeek));
            sb.AppendFormat("\"latestDe\": \"{0}\",", last.De.ToString("D2"));
            sb.AppendFormat("\"e65MissStreak\": {0},", e65Miss);
            sb.AppendFormat("\"alertLevel\": \"{0}\",", alertLevel);
            sb.AppendFormat("\"regimeKey\": \"{0}\",", regime.Regime.ToString());
            sb.AppendFormat("\"regimeSymbol\": \"{0}\",", EscapeJson(regime.RegimeSymbol));
            sb.AppendFormat("\"regimeName\": \"{0}\",", EscapeJson(regime.RegimeName));
            sb.AppendFormat(System.Globalization.CultureInfo.InvariantCulture, "\"qciScore\": {0:F1},", qci.Score);
            sb.AppendFormat("\"qciZone\": \"{0}\",", EscapeJson(qci.Zone));
            sb.AppendFormat("\"recommendedMode\": \"{0}\",", "smart");
            sb.AppendFormat("\"recommendedBudget\": {0},", 576000);
            sb.AppendFormat("\"shouldPauseOptional\": {0},", (e65Miss >= 3).ToString().ToLower());
            sb.AppendFormat("\"actionHeadline\": \"{0}\",", EscapeJson(headline));
            sb.AppendFormat("\"actionDetail\": \"{0}\"", EscapeJson(detail));
            sb.Append("}");

            byte[] buf = Encoding.UTF8.GetBytes(sb.ToString());
            res.ContentType = "application/json; charset=utf-8";
            res.OutputStream.Write(buf, 0, buf.Length);
            res.Close();
        }

        private static void HandleApiHistory(HttpListenerResponse res, int days, string mode = "classic")
        {
            List<LotteryRecord> localRecs;
            lock (dataLock)
            {
                localRecs = records;
            }

            int n = localRecs.Count;
            int start = Math.Max(2, n - days);
            var list = new List<string>();
            int curE65Miss = 0;

            for (int k = start; k < n; k++)
            {
                var past = localRecs.Take(k).ToList();
                var actual = localRecs[k];

                var lotto1D = Program.Compute1DLottoMarginals(past);
                double[,] W;
                var lottoEnergies = Program.ComputeUnifiedLottoPotentials(past, lotto1D, out W);
                var top4 = Program.SelectTop4LoAdaptive(past, lottoEnergies);

                var marginal1D = Program.Compute1DMarginals(past);
                var deEnergies = Program.ComputeUnifiedPotentials2D(past, marginal1D);
                var regime = Program.DetectMarketRegime(past, deEnergies, W, marginal1D);
                var e65 = Program.SelectFactorNeutralDeSet(deEnergies, 65);
                var e42 = Program.SelectFactorNeutralDeSet(deEnergies, 42);
                var e27 = Program.SelectFactorNeutralDeSet(deEnergies, 27);
                var e18 = Program.SelectFactorNeutralDeSet(deEnergies, 18);
                var e50 = Program.SelectFactorNeutralDeSet(deEnergies, 50);
                var e25 = Program.SelectFactorNeutralDeSet(deEnergies, 25);
                var e9 = Program.SelectFactorNeutralDeSet(deEnergies, 9);
                var e4 = Program.SelectFactorNeutralDeSet(deEnergies, 4);
                int e1 = deEnergies[0].State;

                // Lô
                bool hitStl = actual.UniqueLo.Contains(top4[0]) || actual.UniqueLo.Contains(top4[1]);
                int stlHits = 0;
                foreach (var lo in actual.LoList)
                {
                    if (lo == top4[0] || lo == top4[1]) stlHits++;
                }

                // Tam Thủ Lô (STL 2 số + Lô lót 1 số = 3 số)
                int lotHits = 0;
                foreach (var lo in actual.LoList)
                {
                    if (lo == top4[2]) lotHits++;
                }
                bool hitLotLo = lotHits > 0;
                int tamThuHits = stlHits + lotHits;
                bool hitTamThu = tamThuHits > 0;

                bool hitXien2 = actual.UniqueLo.Contains(top4[0]) && actual.UniqueLo.Contains(top4[1]);

                int tuThuHits = 0;
                foreach (var lo in actual.LoList)
                {
                    if (lo == top4[0] || lo == top4[1] || lo == top4[2] || lo == top4[3]) tuThuHits++;
                }
                bool hitTuThu = tuThuHits > 0;

                // Đề
                bool hitE65 = e65.Contains(actual.De);
                bool hitE42 = e42.Contains(actual.De);
                bool hitE27 = e27.Contains(actual.De);
                bool hitE18 = e18.Contains(actual.De);
                bool hitE50 = e50.Contains(actual.De);
                bool hitE25 = e25.Contains(actual.De);
                bool hitE9 = e9.Contains(actual.De);
                bool hitE4 = e4.Contains(actual.De);
                bool hitE1 = (e1 == actual.De);

                var bsmHist = Program.ComputeBsmBasketPotentials2D(past, marginal1D, regime);
                var z5Hist = Program.ComputeZ5Predictions(past, deEnergies, bsmHist, regime);

                // 3D Dual-Mode 5 Pha + CRT Z5∩Z3
                string bt3D;
                List<string> dan3D_4, dan3D_12, dan3D_27, dan3D_36;
                Program.Compute3D_QuantumOptimal(past, out bt3D, out dan3D_4, out dan3D_12, out dan3D_27, out dan3D_36, regime, z5Hist, deEnergies);

                string actual3D = (actual.Gdb != null && actual.Gdb.Length >= 3) ? actual.Gdb.Substring(actual.Gdb.Length - 3) : "";
                bool hit3D = !string.IsNullOrEmpty(actual3D) && dan3D_12.Contains(actual3D);
                bool hit3D_27 = !string.IsNullOrEmpty(actual3D) && dan3D_27.Contains(actual3D);

                // 4D Quantum Optimal (Regime-Adaptive 5 Pha + CRT Z5∩Z3)
                string bt4D;
                List<string> dan4D_4, dan4D_16, dan4D_36, dan4D_81;
                Program.Compute4D_QuantumOptimal(past, out bt4D, out dan4D_4, out dan4D_16, out dan4D_36, out dan4D_81, regime, z5Hist, deEnergies);

                string actual4D = (actual.Gdb != null && actual.Gdb.Length >= 4) ? actual.Gdb.Substring(actual.Gdb.Length - 4) : "";
                bool hit4D_4  = !string.IsNullOrEmpty(actual4D) && dan4D_4.Contains(actual4D);
                bool hit4D_16 = !string.IsNullOrEmpty(actual4D) && dan4D_16.Contains(actual4D);
                bool hit4D_36 = !string.IsNullOrEmpty(actual4D) && dan4D_36.Contains(actual4D);
                bool hit4D_81 = !string.IsNullOrEmpty(actual4D) && dan4D_81.Contains(actual4D);

                // Tính toán hiệu quả tài chính danh mục đồng bộ từ ComputePortfolioAllocation (Lô 27k→96k, Đề 1k→96k)
                var histPlan = Program.ComputePortfolioAllocation(mode == "smart" ? 576000 : 500000, mode, regime.Regime, 23, curE65Miss);
                long dayCost = histPlan.TotalAllocated;

                int loHits1 = actual.LoList.Count(x => x == top4[0]);
                int loHits2 = actual.LoList.Count(x => x == top4[1]);
                long revLo = ((long)loHits1 * histPlan.StPts1 + (long)loHits2 * histPlan.StPts2 + (long)lotHits * histPlan.LotPts) * Program.LOTTO_PAYOUT_PER_PT;
                if (hitXien2 && histPlan.CostXien2Stl > 0) revLo += (long)(histPlan.CostXien2Stl * 16.5);

                long revDe = 0;
                if (z5Hist.Dan42_Block.Contains(actual.De))
                {
                    revDe += histPlan.C42 * 96L;
                }
                else if (z5Hist.Dan65_Coupled.Contains(actual.De))
                {
                    revDe += histPlan.C65 * 96L;
                }
                if (hitE27 && histPlan.C27 > 0) revDe += histPlan.C27 * 96L;
                if (hitE18 && histPlan.C18 > 0) revDe += histPlan.C18 * 96L;
                if (hitE4 && histPlan.C4 > 0) revDe += histPlan.C4 * 96L;

                long rev3D = 0;
                if (hit3D_27) rev3D += histPlan.Unit3D_27 * 960L;
                if (hit3D) rev3D += histPlan.Unit3D_12 * 960L;

                long rev4D = 0;
                if (hit4D_81) rev4D += histPlan.Unit4D_81 * 8880L;
                if (hit4D_36) rev4D += histPlan.Unit4D_36 * 8880L;
                if (hit4D_16) rev4D += histPlan.Unit4D_16 * 8880L;
                if (hit4D_4) rev4D += histPlan.Unit4D_4 * 8880L;

                if (z5Hist.Dan65_Coupled.Contains(actual.De)) curE65Miss = 0;
                else curE65Miss++;

                long totalRevenue = revLo + revDe + rev3D + rev4D;
                long netPnl = totalRevenue - dayCost;
                bool isWin = netPnl >= 0;
                bool isBreakEven = totalRevenue >= (long)(dayCost * 0.95);

                var sbRow = new StringBuilder();
                sbRow.Append("{");
                sbRow.AppendFormat("\"date\": \"{0}\",", actual.Date);
                sbRow.AppendFormat("\"dayOfWeek\": \"{0}\",", EscapeJson(actual.DayOfWeek));
                sbRow.AppendFormat("\"regime\": \"{0}\",", EscapeJson(regime.RegimeSymbol));
                sbRow.AppendFormat("\"regimeName\": \"{0}\",", EscapeJson(regime.RegimeName));
                sbRow.AppendFormat("\"bsmFactor\": \"{0}\",", EscapeJson(regime.CompressedFactor));
                sbRow.AppendFormat("\"gdb\": \"{0}\",", actual.Gdb);
                sbRow.AppendFormat("\"de\": {0},", actual.De);
                sbRow.AppendFormat("\"actual3D\": \"{0}\",", actual3D);
                sbRow.AppendFormat("\"actual4D\": \"{0}\",", actual4D);
                sbRow.AppendFormat("\"btLo\": {0},", top4[0]);
                sbRow.AppendFormat("\"stLo\": {0},", top4[1]);
                sbRow.AppendFormat("\"tuThu3\": {0},", top4[2]);
                sbRow.AppendFormat("\"tuThu4\": {0},", top4[3]);
                sbRow.AppendFormat("\"hitStl\": {0},", hitStl.ToString().ToLower());
                sbRow.AppendFormat("\"stlHits\": {0},", stlHits);
                sbRow.AppendFormat("\"hitTamThu\": {0},", hitTamThu.ToString().ToLower());
                sbRow.AppendFormat("\"tamThuHits\": {0},", tamThuHits);
                sbRow.AppendFormat("\"hitLotLo\": {0},", hitLotLo.ToString().ToLower());
                sbRow.AppendFormat("\"lotHits\": {0},", lotHits);
                sbRow.AppendFormat("\"hitTuThu\": {0},", hitTuThu.ToString().ToLower());
                sbRow.AppendFormat("\"tuThuHits\": {0},", tuThuHits);
                sbRow.AppendFormat("\"hitXien2\": {0},", hitXien2.ToString().ToLower());
                sbRow.AppendFormat("\"hitE65\": {0},", hitE65.ToString().ToLower());
                sbRow.AppendFormat("\"hitE42\": {0},", hitE42.ToString().ToLower());
                sbRow.AppendFormat("\"hitE27\": {0},", hitE27.ToString().ToLower());
                sbRow.AppendFormat("\"hitE18\": {0},", hitE18.ToString().ToLower());
                sbRow.AppendFormat("\"hitE50\": {0},", hitE50.ToString().ToLower());
                sbRow.AppendFormat("\"hitE25\": {0},", hitE25.ToString().ToLower());
                sbRow.AppendFormat("\"hitE9\": {0},", hitE9.ToString().ToLower());
                sbRow.AppendFormat("\"hitE4\": {0},", hitE4.ToString().ToLower());
                sbRow.AppendFormat("\"hitE1\": {0},", hitE1.ToString().ToLower());
                sbRow.AppendFormat("\"e1\": {0},", e1);
                sbRow.AppendFormat("\"hit3D\": {0},", hit3D.ToString().ToLower());
                sbRow.AppendFormat("\"hit3D_27\": {0},", hit3D_27.ToString().ToLower());
                sbRow.AppendFormat("\"hit4D_4\": {0},", hit4D_4.ToString().ToLower());
                sbRow.AppendFormat("\"hit4D_16\": {0},", hit4D_16.ToString().ToLower());
                sbRow.AppendFormat("\"hit4D_36\": {0},", hit4D_36.ToString().ToLower());
                sbRow.AppendFormat("\"hit4D_81\": {0},", hit4D_81.ToString().ToLower());
                sbRow.AppendFormat("\"revLo\": {0},", revLo);
                sbRow.AppendFormat("\"revDe\": {0},", revDe);
                sbRow.AppendFormat("\"rev3D\": {0},", rev3D);
                sbRow.AppendFormat("\"rev4D\": {0},", rev4D);
                sbRow.AppendFormat("\"revenue\": {0},", totalRevenue);
                sbRow.AppendFormat("\"pnl\": {0},", netPnl);
                sbRow.AppendFormat("\"isWin\": {0},", isWin.ToString().ToLower());
                sbRow.AppendFormat("\"isBreakEven\": {0}", isBreakEven.ToString().ToLower());
                sbRow.Append("}");
                list.Add(sbRow.ToString());
            }

            string json = "[" + string.Join(",", list) + "]";
            byte[] buf = Encoding.UTF8.GetBytes(json);
            res.ContentType = "application/json; charset=utf-8";
            res.OutputStream.Write(buf, 0, buf.Length);
            res.Close();
        }

        private static void HandleApiParseResult(HttpListenerRequest req, HttpListenerResponse res)
        {
            string body;
            using (var reader = new StreamReader(req.InputStream, req.ContentEncoding))
            {
                body = reader.ReadToEnd();
            }

            var parsed = ParseDailyLotteryText(body);
            byte[] buf = Encoding.UTF8.GetBytes(parsed);
            res.ContentType = "application/json; charset=utf-8";
            res.OutputStream.Write(buf, 0, buf.Length);
            res.Close();
        }

        private static void HandleApiSaveResult(HttpListenerRequest req, HttpListenerResponse res)
        {
            string body;
            using (var reader = new StreamReader(req.InputStream, req.ContentEncoding))
            {
                body = reader.ReadToEnd();
            }

            string resultJson = SaveDailyLotteryRecord(body);
            byte[] buf = Encoding.UTF8.GetBytes(resultJson);
            res.ContentType = "application/json; charset=utf-8";
            res.OutputStream.Write(buf, 0, buf.Length);
            res.Close();
        }

        // Bóc tách thông minh văn bản xổ số được dán vào
        public static string ParseDailyLotteryText(string rawText)
        {
            if (string.IsNullOrWhiteSpace(rawText))
            {
                return "{\"valid\": false, \"error\": \"Văn bản trống\"}";
            }

            // 1. Tìm ngày hợp lệ nếu có và loại bỏ toàn bộ ngày/giờ/nhiễu khỏi văn bản
            bool dateDetected = false;
            string dateStr = DateTime.Today.ToString("yyyy-MM-dd");
            string textWithoutDate = rawText;

            var dmyMatches = Regex.Matches(rawText, @"\b(\d{1,2})[\/\-\.](\d{1,2})[\/\-\.](\d{4})\b");
            foreach (Match m in dmyMatches)
            {
                int day, month, year;
                if (int.TryParse(m.Groups[1].Value, out day) &&
                    int.TryParse(m.Groups[2].Value, out month) &&
                    int.TryParse(m.Groups[3].Value, out year) &&
                    year >= 2000 && year <= 2100 && month >= 1 && month <= 12 && day >= 1 && day <= DateTime.DaysInMonth(year, month))
                {
                    if (!dateDetected)
                    {
                        dateStr = string.Format("{0:D4}-{1:D2}-{2:D2}", year, month, day);
                        dateDetected = true;
                    }
                    textWithoutDate = textWithoutDate.Replace(m.Value, " ");
                }
            }

            var ymdMatches = Regex.Matches(textWithoutDate, @"\b(\d{4})[\/\-\.](\d{1,2})[\/\-\.](\d{1,2})\b");
            foreach (Match m in ymdMatches)
            {
                int year, month, day;
                if (int.TryParse(m.Groups[1].Value, out year) &&
                    int.TryParse(m.Groups[2].Value, out month) &&
                    int.TryParse(m.Groups[3].Value, out day) &&
                    year >= 2000 && year <= 2100 && month >= 1 && month <= 12 && day >= 1 && day <= DateTime.DaysInMonth(year, month))
                {
                    if (!dateDetected)
                    {
                        dateStr = string.Format("{0:D4}-{1:D2}-{2:D2}", year, month, day);
                        dateDetected = true;
                    }
                    textWithoutDate = textWithoutDate.Replace(m.Value, " ");
                }
            }

            if (!dateDetected)
            {
                // Gợi ý ngày tiếp theo của bản ghi cuối cùng
                lock (dataLock)
                {
                    if (records != null && records.Count > 0)
                    {
                        DateTime lastD;
                        if (DateTime.TryParseExact(records[records.Count - 1].Date, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out lastD))
                        {
                            dateStr = lastD.AddDays(1).ToString("yyyy-MM-dd");
                        }
                    }
                }
            }

            // Loại bỏ giờ quay (vd 18:30, 18h15) và ngày ngắn (vd 02/12) để tránh làm nhiễu dãy số
            textWithoutDate = Regex.Replace(textWithoutDate, @"\b\d{1,2}[:hH]\d{2}(:\d{2})?\b", " ");
            textWithoutDate = Regex.Replace(textWithoutDate, @"\b\d{1,2}\/\d{1,2}\b", " ");

            DateTime dt;
            if (!DateTime.TryParseExact(dateStr, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out dt))
            {
                dt = DateTime.Today;
                dateStr = dt.ToString("yyyy-MM-dd");
            }
            string dayOfWeek = GetVietnameseDayOfWeek(dt);

            string gdb = "";
            string g1 = "";
            var g2 = new List<string>();
            var g3 = new List<string>();
            var g4 = new List<string>();
            var g5 = new List<string>();
            var g6 = new List<string>();
            var g7 = new List<string>();

            // 2. Bóc tách mọi token số 2-5 chữ số
            var matches = Regex.Matches(textWithoutDate, @"\b\d{2,5}\b");
            var allTokens = new List<string>();
            foreach (Match m in matches)
            {
                allTokens.Add(m.Value);
            }

            // Phương án chuẩn xác nhất: Cửa sổ trượt khớp đúng cấu trúc độ dài 27 giải XSMB [5x10, 4x10, 3x3, 2x4]
            int[] expectedLengths = new int[] {
                5, 5, 5, 5, 5, 5, 5, 5, 5, 5,
                4, 4, 4, 4, 4, 4, 4, 4, 4, 4,
                3, 3, 3,
                2, 2, 2, 2
            };
            int matchedStart = -1;
            if (allTokens.Count >= 27)
            {
                for (int s = 0; s <= allTokens.Count - 27; s++)
                {
                    bool ok = true;
                    for (int k = 0; k < 27; k++)
                    {
                        if (allTokens[s + k].Length != expectedLengths[k])
                        {
                            ok = false;
                            break;
                        }
                    }
                    if (ok)
                    {
                        matchedStart = s;
                        break;
                    }
                }
            }

            if (matchedStart >= 0)
            {
                gdb = allTokens[matchedStart + 0];
                g1 = allTokens[matchedStart + 1];
                g2.Add(allTokens[matchedStart + 2]);
                g2.Add(allTokens[matchedStart + 3]);
                for (int i = 4; i < 10; i++) g3.Add(allTokens[matchedStart + i]);
                for (int i = 10; i < 14; i++) g4.Add(allTokens[matchedStart + i]);
                for (int i = 14; i < 20; i++) g5.Add(allTokens[matchedStart + i]);
                for (int i = 20; i < 23; i++) g6.Add(allTokens[matchedStart + i]);
                for (int i = 23; i < 27; i++) g7.Add(allTokens[matchedStart + i]);
            }
            else
            {
                // Phương án 2: Bóc tách theo nhãn dòng (hỗ trợ cả có dấu/không dấu & đảo ngược G7 -> ĐB)
                var lines = textWithoutDate.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                foreach (var line in lines)
                {
                    string l = line.ToLower().Trim();
                    string lineBody = Regex.Replace(line, @"^\s*((?:giải|giai)\s*(?:đặc\s*biệt|dac\s*biet|nhất|nhat|nhì|nhi|ba|tư|tu|năm|nam|sáu|sau|bảy|bay|[1-7])|g\.?\s*(?:đb|db|[1-7])|đặc\s*biệt|dac\s*biet|gđb|gdb|đb|db)\s*[:\-\.]?\s*", "", RegexOptions.IgnoreCase);
                    var numMatches = Regex.Matches(lineBody, @"\b\d{1,5}\b");
                    var lineNums = new List<string>();
                    foreach (Match nm in numMatches)
                    {
                        if (nm.Value.Length >= 2 || Regex.IsMatch(l, @"(g\.?\s*7|(?:giải|giai)\s*(bảy|bay|7))"))
                        {
                            lineNums.Add(nm.Value);
                        }
                    }

                    if ((Regex.IsMatch(l, @"(đặc\s*biệt|dac\s*biet|\bg\.?\s*đb\b|\bg\.?\s*db\b|\bgđb\b|\bgdb\b|\bđb\b|\bdb\b)")) && lineNums.Count > 0 && string.IsNullOrEmpty(gdb))
                    {
                        gdb = lineNums[0].PadLeft(5, '0');
                    }
                    else if ((Regex.IsMatch(l, @"((?:giải|giai)\s*(nhất|nhat|1)|\bg\.?1\b)")) && lineNums.Count > 0 && string.IsNullOrEmpty(g1))
                    {
                        g1 = lineNums[0].PadLeft(5, '0');
                    }
                    else if ((Regex.IsMatch(l, @"((?:giải|giai)\s*(nhì|nhi|2)|\bg\.?2\b)")) && lineNums.Count > 0 && g2.Count < 2)
                    {
                        foreach (var nStr in lineNums) if (g2.Count < 2) g2.Add(nStr.PadLeft(5, '0'));
                    }
                    else if ((Regex.IsMatch(l, @"((?:giải|giai)\s*(ba|3)|\bg\.?3\b)")) && lineNums.Count > 0 && g3.Count < 6)
                    {
                        foreach (var nStr in lineNums) if (g3.Count < 6) g3.Add(nStr.PadLeft(5, '0'));
                    }
                    else if ((Regex.IsMatch(l, @"((?:giải|giai)\s*(tư|tu|4)|\bg\.?4\b)")) && lineNums.Count > 0 && g4.Count < 4)
                    {
                        foreach (var nStr in lineNums) if (g4.Count < 4) g4.Add(nStr.PadLeft(4, '0'));
                    }
                    else if ((Regex.IsMatch(l, @"((?:giải|giai)\s*(năm|nam|5)|\bg\.?5\b)")) && lineNums.Count > 0 && g5.Count < 6)
                    {
                        foreach (var nStr in lineNums) if (g5.Count < 6) g5.Add(nStr.PadLeft(4, '0'));
                    }
                    else if ((Regex.IsMatch(l, @"((?:giải|giai)\s*(sáu|sau|6)|\bg\.?6\b)")) && lineNums.Count > 0 && g6.Count < 3)
                    {
                        foreach (var nStr in lineNums) if (g6.Count < 3) g6.Add(nStr.PadLeft(3, '0'));
                    }
                    else if ((Regex.IsMatch(l, @"((?:giải|giai)\s*(bảy|bay|7)|\bg\.?7\b)")) && lineNums.Count > 0 && g7.Count < 4)
                    {
                        foreach (var nStr in lineNums) if (g7.Count < 4) g7.Add(nStr.PadLeft(2, '0'));
                    }
                }

                // Phương án 3 (dự phòng): Chỉ dùng khi KHÔNG có bất kỳ nhãn nào nhưng có đúng 27 số 2-5 chữ số
                int labelCount = (!string.IsNullOrEmpty(gdb) ? 1 : 0) + (!string.IsNullOrEmpty(g1) ? 1 : 0) + g2.Count + g3.Count + g4.Count + g5.Count + g6.Count + g7.Count;
                if (labelCount == 0 && allTokens.Count == 27)
                {
                    g2.Clear(); g3.Clear(); g4.Clear(); g5.Clear(); g6.Clear(); g7.Clear();
                    gdb = allTokens[0].PadLeft(5, '0');
                    g1 = allTokens[1].PadLeft(5, '0');
                    g2.Add(allTokens[2].PadLeft(5, '0'));
                    g2.Add(allTokens[3].PadLeft(5, '0'));
                    for (int i = 4; i < 10; i++) g3.Add(allTokens[i].PadLeft(5, '0'));
                    for (int i = 10; i < 14; i++) g4.Add(allTokens[i].PadLeft(4, '0'));
                    for (int i = 14; i < 20; i++) g5.Add(allTokens[i].PadLeft(4, '0'));
                    for (int i = 20; i < 23; i++) g6.Add(allTokens[i].PadLeft(3, '0'));
                    for (int i = 23; i < 27; i++) g7.Add(allTokens[i].PadLeft(2, '0'));
                }
            }

            // Tính 27 con Lô và Đề
            int de = -1;
            int dau = -1;
            int duoi = -1;
            int tong = -1;
            var loList = new List<int>();

            if (gdb.Length >= 2)
            {
                int.TryParse(gdb.Substring(gdb.Length - 2), out de);
                dau = de / 10;
                duoi = de % 10;
                tong = (dau + duoi) % 10;
            }

            Action<string> addLo = delegate(string p)
            {
                if (!string.IsNullOrEmpty(p) && p.Length >= 2)
                {
                    int v;
                    if (int.TryParse(p.Substring(p.Length - 2), out v)) loList.Add(v);
                }
            };

            addLo(gdb);
            addLo(g1);
            foreach (var p in g2) addLo(p);
            foreach (var p in g3) addLo(p);
            foreach (var p in g4) addLo(p);
            foreach (var p in g5) addLo(p);
            foreach (var p in g6) addLo(p);
            foreach (var p in g7) addLo(p);

            bool allPrizesValid = gdb.Length == 5 && g1.Length == 5 &&
                g2.Count == 2 && g3.Count == 6 && g4.Count == 4 &&
                g5.Count == 6 && g6.Count == 3 && g7.Count == 4 &&
                loList.Count == 27 && de >= 0;

            var sb = new StringBuilder();
            sb.Append("{");
            sb.AppendFormat("\"valid\": {0},", allPrizesValid.ToString().ToLower());
            sb.AppendFormat("\"dateDetected\": {0},", dateDetected.ToString().ToLower());
            sb.AppendFormat("\"date\": \"{0}\",", dateStr);
            sb.AppendFormat("\"dayOfWeek\": \"{0}\",", EscapeJson(dayOfWeek));
            sb.AppendFormat("\"gdb\": \"{0}\",", gdb);
            sb.AppendFormat("\"g1\": \"{0}\",", g1);
            sb.AppendFormat("\"g2\": [{0}],", string.Join(",", g2.Select(x => "\"" + x + "\"")));
            sb.AppendFormat("\"g3\": [{0}],", string.Join(",", g3.Select(x => "\"" + x + "\"")));
            sb.AppendFormat("\"g4\": [{0}],", string.Join(",", g4.Select(x => "\"" + x + "\"")));
            sb.AppendFormat("\"g5\": [{0}],", string.Join(",", g5.Select(x => "\"" + x + "\"")));
            sb.AppendFormat("\"g6\": [{0}],", string.Join(",", g6.Select(x => "\"" + x + "\"")));
            sb.AppendFormat("\"g7\": [{0}],", string.Join(",", g7.Select(x => "\"" + x + "\"")));
            sb.AppendFormat("\"de\": {0},", de);
            sb.AppendFormat("\"dau\": {0},", dau);
            sb.AppendFormat("\"duoi\": {0},", duoi);
            sb.AppendFormat("\"tong\": {0},", tong);
            sb.AppendFormat("\"loCount\": {0},", loList.Count);
            sb.AppendFormat("\"loList\": [{0}]", string.Join(",", loList));
            sb.Append("}");

            return sb.ToString();
        }

        public static string SaveDailyLotteryRecord(string jsonPayload)
        {
            // Trích xuất và chuẩn hóa các trường từ payload
            string dateStr = ExtractJsonString(jsonPayload, "date").Trim();
            string dayOfWeek = ExtractJsonString(jsonPayload, "dayOfWeek").Trim();
            string gdbRaw = ExtractJsonString(jsonPayload, "gdb").Trim();
            string g1Raw = ExtractJsonString(jsonPayload, "g1").Trim();

            var g2Raw = ExtractJsonArray(jsonPayload, "g2");
            var g3Raw = ExtractJsonArray(jsonPayload, "g3");
            var g4Raw = ExtractJsonArray(jsonPayload, "g4");
            var g5Raw = ExtractJsonArray(jsonPayload, "g5");
            var g6Raw = ExtractJsonArray(jsonPayload, "g6");
            var g7Raw = ExtractJsonArray(jsonPayload, "g7");

            DateTime parsedDate;
            if (!DateTime.TryParseExact(dateStr, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out parsedDate))
            {
                return "{\"success\": false, \"message\": \"Ngày quay không hợp lệ (định dạng yêu cầu YYYY-MM-DD).\"}";
            }
            if (string.IsNullOrEmpty(dayOfWeek))
            {
                dayOfWeek = GetVietnameseDayOfWeek(parsedDate);
            }

            if (!Regex.IsMatch(gdbRaw, @"^\d{1,5}$") || !Regex.IsMatch(g1Raw, @"^\d{1,5}$"))
            {
                return "{\"success\": false, \"message\": \"Dữ liệu Giải ĐB hoặc Giải Nhất không hợp lệ.\"}";
            }
            string gdb = gdbRaw.PadLeft(5, '0');
            string g1 = g1Raw.PadLeft(5, '0');

            Func<List<string>, int, int, List<string>> normalizeGroup = delegate(List<string> src, int expectedCount, int expectedDigits)
            {
                if (src == null || src.Count != expectedCount) return null;
                var list = new List<string>(expectedCount);
                foreach (var item in src)
                {
                    string s = (item ?? "").Trim();
                    if (!Regex.IsMatch(s, @"^\d+$") || s.Length > expectedDigits) return null;
                    list.Add(s.PadLeft(expectedDigits, '0'));
                }
                return list;
            };

            var g2 = normalizeGroup(g2Raw, 2, 5);
            var g3 = normalizeGroup(g3Raw, 6, 5);
            var g4 = normalizeGroup(g4Raw, 4, 4);
            var g5 = normalizeGroup(g5Raw, 6, 4);
            var g6 = normalizeGroup(g6Raw, 3, 3);
            var g7 = normalizeGroup(g7Raw, 4, 2);

            if (g2 == null || g3 == null || g4 == null || g5 == null || g6 == null || g7 == null)
            {
                return "{\"success\": false, \"message\": \"Cơ cấu 27 giải không chuẩn XSMB (yêu cầu ĐB/G1/G2(2)/G3(6) 5 số, G4(4)/G5(6) 4 số, G6(3) 3 số, G7(4) 2 số).\"}";
            }

            int de = int.Parse(gdb.Substring(gdb.Length - 2));
            int dau = de / 10;
            int duoi = de % 10;
            int tong = (dau + duoi) % 10;

            var all27Lo = new List<int>();
            Action<string> addLo = delegate(string p)
            {
                if (!string.IsNullOrEmpty(p) && p.Length >= 2)
                {
                    int v;
                    if (int.TryParse(p.Substring(p.Length - 2), out v)) all27Lo.Add(v);
                }
            };

            addLo(gdb);
            addLo(g1);
            foreach (var p in g2) addLo(p);
            foreach (var p in g3) addLo(p);
            foreach (var p in g4) addLo(p);
            foreach (var p in g5) addLo(p);
            foreach (var p in g6) addLo(p);
            foreach (var p in g7) addLo(p);

            if (all27Lo.Count != 27)
            {
                return string.Format("{{\"success\": false, \"message\": \"Số lượng lô giải mã không đủ 27 giải (hiện có {0} giải).\"}}", all27Lo.Count);
            }

            var uniqueLo = new HashSet<int>(all27Lo);
            var sortedUnique = uniqueLo.OrderBy(x => x).Select(x => x.ToString("D2")).ToList();
            string sortedUniqueLoStr = string.Join(",", sortedUnique);
            string all27LoStr = string.Join(",", all27Lo.Select(x => x.ToString("D2")));
            string combinedDigits = gdb + g1 + string.Join("", g2) + string.Join("", g3) + string.Join("", g4) + string.Join("", g5) + string.Join("", g6) + string.Join("", g7);

            lock (dataLock)
            {
                // Kiểm tra xem ngày này đã tồn tại chưa
                if (records.Any(r => r.Date == dateStr))
                {
                    return string.Format("{{\"success\": false, \"message\": \"Kết quả kỳ ngày {0} đã tồn tại trong CSDL!\"}}", dateStr);
                }

                int newId = records.Count > 0 ? records.Max(r => r.Id) + 1 : 1;

                string csvLine = string.Format("{0},{1},\"{2}\",{3},{4},\"{5}\",\"{6}\",\"{7}\",\"{8}\",\"{9}\",\"{10}\",{11},{12},{13},{14},{15},\"{16}\",\"{17}\",\"{18}\"",
                    newId, dateStr, dayOfWeek, gdb, g1,
                    string.Join(",", g2), string.Join(",", g3), string.Join(",", g4), string.Join(",", g5), string.Join(",", g6), string.Join(",", g7),
                    de, dau, duoi, tong, uniqueLo.Count, sortedUniqueLoStr, all27LoStr, combinedDigits);

                bool isChronologicalAppend = records.Count == 0 || string.CompareOrdinal(dateStr, records[records.Count - 1].Date) > 0;
                if (isChronologicalAppend)
                {
                    bool endsWithNewline = false;
                    if (File.Exists(csvFilePath))
                    {
                        using (var fs = new FileStream(csvFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                        {
                            if (fs.Length > 0)
                            {
                                fs.Seek(-1, SeekOrigin.End);
                                int lastByte = fs.ReadByte();
                                endsWithNewline = (lastByte == '\n' || lastByte == '\r');
                            }
                            else
                            {
                                endsWithNewline = true;
                            }
                        }
                    }
                    File.AppendAllText(csvFilePath, (endsWithNewline ? "" : "\r\n") + csvLine, Encoding.UTF8);
                }
                else
                {
                    // Chèn đúng vị trí theo trình tự ngày nếu người dùng nhập bù kỳ cũ
                    var allLines = File.ReadAllLines(csvFilePath, Encoding.UTF8).Where(l => !string.IsNullOrWhiteSpace(l)).ToList();
                    int insertIdx = allLines.Count;
                    for (int idx = 1; idx < allLines.Count; idx++)
                    {
                        string[] cols = allLines[idx].Split(',');
                        if (cols.Length > 1 && string.CompareOrdinal(cols[1].Trim(), dateStr) > 0)
                        {
                            insertIdx = idx;
                            break;
                        }
                    }
                    allLines.Insert(insertIdx, csvLine);
                    File.WriteAllLines(csvFilePath, allLines.ToArray(), Encoding.UTF8);
                }

                // Tải lại toàn bộ dữ liệu vào bộ nhớ & vô hiệu hóa cache chuỗi âm
                records = Program.LoadData(csvFilePath);
                cachedStreakCount = -1;
                cachedStreakDate = "";

                // Tự động đồng bộ lên GitHub (nếu có cấu hình GITHUB_TOKEN & GITHUB_REPO)
                PushToGitHubAsync();
            }

            return string.Format("{{\"success\": true, \"message\": \"Đã nạp thành công kết quả ngày {0}! Tổng số kỳ lịch sử hiện tại: {1} kỳ.\", \"totalRecords\": {1}}}", dateStr, records.Count);
        }

        private static void TrySyncFromGitHubOnStartup()
        {
            try
            {
                string ghRepo = Environment.GetEnvironmentVariable("GITHUB_REPO");
                string ghToken = Environment.GetEnvironmentVariable("GITHUB_TOKEN");
                string ghBranch = Environment.GetEnvironmentVariable("GITHUB_BRANCH");
                if (string.IsNullOrEmpty(ghBranch)) ghBranch = "main";

                if (string.IsNullOrEmpty(ghRepo)) return;

                ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072; // Tls12
                Console.WriteLine(">> [GITHUB SYNC] Đang kiểm tra CSDL mới nhất từ GitHub: " + ghRepo);

                string url = string.Format("https://raw.githubusercontent.com/{0}/{1}/data/lottery_master.csv", ghRepo, ghBranch);
                using (var wc = new WebClient())
                {
                    wc.Encoding = Encoding.UTF8;
                    wc.Headers.Add("User-Agent", "TidsEngine-Web");
                    if (!string.IsNullOrEmpty(ghToken))
                    {
                        wc.Headers.Add("Authorization", "token " + ghToken);
                    }
                    string remoteCsv = wc.DownloadString(url);
                    if (!string.IsNullOrEmpty(remoteCsv))
                    {
                        var remoteLines = remoteCsv.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                        var localLines = File.Exists(csvFilePath) ? File.ReadAllLines(csvFilePath) : new string[0];
                        if (remoteLines.Length > localLines.Length)
                        {
                            File.WriteAllText(csvFilePath, remoteCsv, Encoding.UTF8);
                            lock (dataLock)
                            {
                                records = Program.LoadData(csvFilePath);
                                cachedStreakCount = -1;
                                cachedStreakDate = "";
                            }
                            Console.WriteLine(string.Format(">> [GITHUB SYNC] Tải thành công CSDL mới từ GitHub ({0} bản ghi).", records.Count));
                        }
                        else
                        {
                            Console.WriteLine(">> [GITHUB SYNC] CSDL cục bộ đã đồng nhất với GitHub.");
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("[GITHUB SYNC CẢNH BÁO] Không thể nạp dữ liệu từ GitHub: " + ex.Message);
            }
        }

        public static void PushToGitHubAsync()
        {
            ThreadPool.QueueUserWorkItem(state =>
            {
                try
                {
                    string ghRepo = Environment.GetEnvironmentVariable("GITHUB_REPO");
                    string ghToken = Environment.GetEnvironmentVariable("GITHUB_TOKEN");
                    string ghBranch = Environment.GetEnvironmentVariable("GITHUB_BRANCH");
                    if (string.IsNullOrEmpty(ghBranch)) ghBranch = "main";

                    if (string.IsNullOrEmpty(ghRepo) || string.IsNullOrEmpty(ghToken)) return;

                    ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072; // Tls12
                    Console.WriteLine(">> [GITHUB SYNC] Đang tự động lưu CSDL lên GitHub: " + ghRepo);

                    // 1. Lấy SHA của file hiện tại trên GitHub
                    string apiUrl = string.Format("https://api.github.com/repos/{0}/contents/data/lottery_master.csv?ref={1}", ghRepo, ghBranch);
                    string sha = "";
                    try
                    {
                        using (var wc = new WebClient())
                        {
                            wc.Encoding = Encoding.UTF8;
                            wc.Headers.Add("User-Agent", "TidsEngine-Web");
                            wc.Headers.Add("Authorization", "Bearer " + ghToken);
                            wc.Headers.Add("Accept", "application/vnd.github.v3+json");
                            string json = wc.DownloadString(apiUrl);
                            sha = ExtractJsonString(json, "sha");
                        }
                    }
                    catch { }

                    // 2. Đọc file local và Base64
                    byte[] fileBytes;
                    lock (dataLock)
                    {
                        fileBytes = File.ReadAllBytes(csvFilePath);
                    }
                    string base64Content = Convert.ToBase64String(fileBytes);

                    // 3. Gửi PUT commit lên GitHub API
                    using (var wc = new WebClient())
                    {
                        wc.Encoding = Encoding.UTF8;
                        wc.Headers.Add("User-Agent", "TidsEngine-Web");
                        wc.Headers.Add("Authorization", "Bearer " + ghToken);
                        wc.Headers.Add("Accept", "application/vnd.github.v3+json");
                        wc.Headers.Add("Content-Type", "application/json");

                        string payload = string.Format("{{\"message\": \"Auto update lottery result {0}\", \"content\": \"{1}\", \"sha\": \"{2}\", \"branch\": \"{3}\"}}",
                            DateTime.Now.ToString("yyyy-MM-dd HH:mm"), base64Content, sha, ghBranch);

                        wc.UploadString(string.Format("https://api.github.com/repos/{0}/contents/data/lottery_master.csv", ghRepo), "PUT", payload);
                        Console.WriteLine(">> [GITHUB SYNC] ĐÃ ĐỒNG BỘ THÀNH CÔNG LÊN GITHUB REPO VĨNH VIỄN!");
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine("[GITHUB SYNC LỖI ĐẨY DỮ LIỆU]: " + ex.Message);
                }
            });
        }

        private static string GetVietnameseDayOfWeek(DateTime dt)
        {
            switch (dt.DayOfWeek)
            {
                case DayOfWeek.Monday: return "Thứ hai";
                case DayOfWeek.Tuesday: return "Thứ ba";
                case DayOfWeek.Wednesday: return "Thứ tư";
                case DayOfWeek.Thursday: return "Thứ năm";
                case DayOfWeek.Friday: return "Thứ sáu";
                case DayOfWeek.Saturday: return "Thứ bảy";
                case DayOfWeek.Sunday: return "Chủ nhật";
                default: return "Thứ hai";
            }
        }

        private static string EscapeJson(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "\\r").Replace("\n", "\\n").Replace("\t", "\\t");
        }

        private static string ExtractJsonString(string json, string key)
        {
            var m = Regex.Match(json, "\"" + key + "\"\\s*:\\s*\"([^\"]*)\"");
            return m.Success ? m.Groups[1].Value : "";
        }

        private static List<string> ExtractJsonArray(string json, string key)
        {
            var res = new List<string>();
            var m = Regex.Match(json, "\"" + key + "\"\\s*:\\s*\\[([^\\]]*)\\]");
            if (m.Success)
            {
                var inner = m.Groups[1].Value;
                var items = inner.Split(new char[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
                foreach (var item in items)
                {
                    string clean = item.Trim().Trim('\"', '\'');
                    if (!string.IsNullOrEmpty(clean)) res.Add(clean);
                }
            }
            return res;
        }
    }
}

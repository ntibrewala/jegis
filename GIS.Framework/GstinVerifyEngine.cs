using System;
using System.Collections.Generic;
using System.Data;
using System.Text.RegularExpressions;
using GIS.Framework.Helpers;
using GIS.Framework.Interfaces;
using GIS.Framework.Models;
using Newtonsoft.Json.Linq;

namespace GIS.Framework
{
    public class GstinVerifyContext
    {
        public ApiCredentials Credentials { get; set; }
        public string LookupBaseUrl { get; set; }
        public string AuthUrl { get; set; }
        public string ExistingSapBpSummary { get; set; }
        // Key = GSTCode with leading zeros trimmed (e.g. "1", "24", "29", "36") -> (SapStateCode, StateName)
        public Dictionary<string, Tuple<string, string>> SapStatesByGstCode { get; set; }
    }

    public class GstinDetailsResult
    {
        public bool Success { get; set; }
        public string ErrorMessage { get; set; }
        public string RawResponse { get; set; }

        public string Gstin { get; set; }
        public string Pan { get; set; }
        public string TradeName { get; set; }
        public string LegalName { get; set; }
        public string AddrBnm { get; set; }
        public string AddrBno { get; set; }
        public string AddrFlno { get; set; }
        public string AddrSt { get; set; }
        public string AddrLoc { get; set; }
        public string StateCode { get; set; }
        public string SapStateCode { get; set; }
        public string StateName { get; set; }
        public string Pincode { get; set; }
        public string TaxpayerType { get; set; }
        public string TaxpayerTypeDesc { get; set; }
        public int SapGstTypeCode { get; set; }
        public string SapGstTypeName { get; set; }
        public string Status { get; set; }
        public string StatusDesc { get; set; }
        public string BlockStatus { get; set; }
        public string BlockStatusDesc { get; set; }
        public string RegistrationDate { get; set; }
        public string DeregistrationDate { get; set; }
        public string FullAddress { get; set; }
        public string ExistingSapBpSummary { get; set; }
    }

    public static class GstinVerifyEngine
    {
        private static readonly Regex GstinRegex = new Regex(
            @"^[0-9]{2}[A-Z]{5}[0-9]{4}[A-Z]{1}[1-9A-Z]{1}Z[0-9A-Z]{1}$",
            RegexOptions.Compiled);

        private const string DEFAULT_GSTIN_LOOKUP_URL = "https://einvapi.charteredinfo.com/eivital/dec/v1.04/Master/gstin/";

        // Fallback static India State map (used only if OCST query returns no match)
        private static readonly Dictionary<string, Tuple<string, string>> FallbackIndiaStates = new Dictionary<string, Tuple<string, string>>
        {
            { "1", Tuple.Create("JK", "Jammu & Kashmir") },
            { "2", Tuple.Create("HP", "Himachal Pradesh") },
            { "3", Tuple.Create("PB", "Punjab") },
            { "4", Tuple.Create("CH", "Chandigarh") },
            { "5", Tuple.Create("UT", "Uttarakhand") },
            { "6", Tuple.Create("HR", "Haryana") },
            { "7", Tuple.Create("DL", "Delhi") },
            { "8", Tuple.Create("RJ", "Rajasthan") },
            { "9", Tuple.Create("UP", "Uttar Pradesh") },
            { "10", Tuple.Create("BH", "Bihar") },
            { "11", Tuple.Create("SK", "Sikkim") },
            { "12", Tuple.Create("ARN", "Arunachal Pradesh") },
            { "13", Tuple.Create("NL", "Nagaland") },
            { "14", Tuple.Create("MN", "Manipur") },
            { "15", Tuple.Create("MZ", "Mizoram") },
            { "16", Tuple.Create("TR", "Tripura") },
            { "17", Tuple.Create("ML", "Meghalaya") },
            { "18", Tuple.Create("AS", "Assam") },
            { "19", Tuple.Create("WB", "West Bengal") },
            { "20", Tuple.Create("JH", "Jharkhand") },
            { "21", Tuple.Create("OR", "Odisha") },
            { "22", Tuple.Create("CT", "Chhattisgarh") },
            { "23", Tuple.Create("MP", "Madhya Pradesh") },
            { "24", Tuple.Create("GJ", "Gujarat") },
            { "25", Tuple.Create("DD", "Daman & Diu") },
            { "26", Tuple.Create("DN", "Dadra & Nagar Haveli") },
            { "27", Tuple.Create("MH", "Maharashtra") },
            { "28", Tuple.Create("AP", "Andhra Pradesh (Old)") },
            { "29", Tuple.Create("KA", "Karnataka") },
            { "30", Tuple.Create("Goa", "Goa") },
            { "31", Tuple.Create("LD", "Lakshadweep") },
            { "32", Tuple.Create("KL", "Kerala") },
            { "33", Tuple.Create("TN", "Tamil Nadu") },
            { "34", Tuple.Create("PY", "Puducherry") },
            { "35", Tuple.Create("AN", "Andaman & Nicobar") },
            { "36", Tuple.Create("TS", "Telangana") },
            { "37", Tuple.Create("AP", "Andhra Pradesh") },
            { "38", Tuple.Create("LA", "Ladakh") }
        };

        /// <summary>
        /// Pre-loads credentials, URLs, live OCST states, and duplicate BP match on the SAP main COM thread
        /// so the background UI/HTTP thread never touches SAPbobsCOM.Company (prevents COM deadlocks).
        /// </summary>
        public static GstinVerifyContext PrepareContextOnMainThread(IDatabaseHelper dbHelper, string initialGstin)
        {
            var ctx = new GstinVerifyContext
            {
                Credentials = CredentialManager.GetDefaultCredentials(dbHelper),
                LookupBaseUrl = DEFAULT_GSTIN_LOOKUP_URL,
                AuthUrl = "https://einvapi.charteredinfo.com/v1.03/dec/auth?action=ACCESSTOKEN",
                SapStatesByGstCode = new Dictionary<string, Tuple<string, string>>()
            };

            try
            {
                var dtUrl = dbHelper.ExecuteQuery("SELECT MAX(\"U_Url\") FROM \"@GIS_EI_OAPI\" WHERE \"U_Action\" = 'GetGSTINDetails'");
                if (dtUrl != null && dtUrl.Rows.Count > 0 && dtUrl.Rows[0][0] != DBNull.Value)
                {
                    string u = dtUrl.Rows[0][0].ToString().Trim();
                    if (!string.IsNullOrEmpty(u)) ctx.LookupBaseUrl = u;
                }
            }
            catch { }

            try
            {
                var dtAuth = dbHelper.ExecuteQuery("SELECT MAX(\"U_Url\") FROM \"@GIS_EI_OAPI\" WHERE \"U_Action\" = 'GenerateKey'");
                if (dtAuth != null && dtAuth.Rows.Count > 0 && dtAuth.Rows[0][0] != DBNull.Value && !string.IsNullOrWhiteSpace(dtAuth.Rows[0][0].ToString()))
                {
                    ctx.AuthUrl = dtAuth.Rows[0][0].ToString().Trim();
                }
                else
                {
                    var dtEwAuth = dbHelper.ExecuteQuery("SELECT MAX(\"U_Url\") FROM \"@GIS_EW_OAPI\" WHERE \"U_Action\" = 'GenerateKey'");
                    if (dtEwAuth != null && dtEwAuth.Rows.Count > 0 && dtEwAuth.Rows[0][0] != DBNull.Value && !string.IsNullOrWhiteSpace(dtEwAuth.Rows[0][0].ToString()))
                    {
                        ctx.AuthUrl = dtEwAuth.Rows[0][0].ToString().Trim();
                    }
                }
            }
            catch { }

            // Load live SAP OCST states for India so State mapping matches exact SAP State codes (e.g., KA, CT, BH, Goa, GJ, TS)
            try
            {
                var dtStates = dbHelper.ExecuteQuery("SELECT \"Code\", \"Name\", \"GSTCode\" FROM \"OCST\" WHERE \"Country\" = 'IN' AND IFNULL(TRIM(\"GSTCode\"), '') <> ''");
                if (dtStates != null)
                {
                    foreach (DataRow r in dtStates.Rows)
                    {
                        string code = r["Code"]?.ToString()?.Trim() ?? "";
                        string name = r["Name"]?.ToString()?.Trim() ?? "";
                        string gstCode = (r["GSTCode"]?.ToString()?.Trim() ?? "").TrimStart('0');
                        if (!string.IsNullOrEmpty(gstCode) && !string.IsNullOrEmpty(code) && !ctx.SapStatesByGstCode.ContainsKey(gstCode))
                        {
                            ctx.SapStatesByGstCode[gstCode] = Tuple.Create(code, name);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                LoggerHelper.Log($"Warning loading OCST states: {ex.Message}");
            }

            string clean = (initialGstin ?? "").Trim().ToUpperInvariant();
            if (!string.IsNullOrEmpty(clean))
            {
                ctx.ExistingSapBpSummary = FindExistingSapBp(dbHelper, clean);
            }

            return ctx;
        }

        /// <summary>
        /// Pure HTTP verification safe to run on any background thread (no SAP COM calls).
        /// </summary>
        public static GstinDetailsResult VerifyGstinUsingContext(GstinVerifyContext ctx, string rawGstin)
        {
            string gstin = (rawGstin ?? "").Trim().ToUpperInvariant();
            LoggerHelper.Log($"--- STARTING GSTIN VERIFICATION (OFF-UI) FOR: {gstin} ---");

            if (string.IsNullOrEmpty(gstin))
                return new GstinDetailsResult { Success = false, ErrorMessage = "Please enter a GSTIN before clicking Verify GST." };

            if (!GstinRegex.IsMatch(gstin))
                return new GstinDetailsResult
                {
                    Success = false,
                    Gstin = gstin,
                    ErrorMessage = $"Invalid GSTIN format: '{gstin}'. A valid GSTIN must be 15 characters (e.g., 36AFHFS8342B1ZZ)."
                };

            try
            {
                var creds = ctx.Credentials;
                var tokenResponse = AuthHelper.FetchTokenHttpOnlySync(creds, ctx.AuthUrl, forceRefresh: false);
                string authToken = tokenResponse?.Data?.AuthToken;
                if (string.IsNullOrEmpty(authToken))
                    return new GstinDetailsResult { Success = false, Gstin = gstin, ErrorMessage = "Failed to acquire CharteredInfo AuthToken." };

                string baseUrl = string.IsNullOrWhiteSpace(ctx.LookupBaseUrl) ? DEFAULT_GSTIN_LOOKUP_URL : ctx.LookupBaseUrl.Trim();
                if (!baseUrl.EndsWith("/")) baseUrl += "/";
                string targetUrl = baseUrl + Uri.EscapeDataString(gstin);

                string apiResponse = ApiRunner.GetRequest(authToken, creds.GSTIN, creds.UserName, creds.AspPassword, creds.AspId, targetUrl);

                if (AuthHelper.IsTokenExpiredError(apiResponse))
                {
                    LoggerHelper.Log($"Token rejected (GSP752) for {creds.GSTIN}. Refreshing token and retrying...");
                    var freshToken = AuthHelper.FetchTokenHttpOnlySync(creds, ctx.AuthUrl, forceRefresh: true);
                    if (!string.IsNullOrEmpty(freshToken?.Data?.AuthToken))
                    {
                        apiResponse = ApiRunner.GetRequest(freshToken.Data.AuthToken, creds.GSTIN, creds.UserName, creds.AspPassword, creds.AspId, targetUrl);
                    }
                }

                var parsed = ParseGstinResponse(gstin, apiResponse);
                if (parsed.Success)
                {
                    ApplyStateInfo(ctx, parsed);
                    parsed.ExistingSapBpSummary = ctx.ExistingSapBpSummary;
                }
                return parsed;
            }
            catch (Exception ex)
            {
                LoggerHelper.LogError("GstinVerifyEngine.VerifyGstinUsingContext", ex);
                return new GstinDetailsResult { Success = false, Gstin = gstin, ErrorMessage = ex.Message };
            }
        }

        public static GstinDetailsResult VerifyGstin(IDatabaseHelper dbHelper, string rawGstin)
        {
            var ctx = PrepareContextOnMainThread(dbHelper, rawGstin);
            return VerifyGstinUsingContext(ctx, rawGstin);
        }

        private static string FindExistingSapBp(IDatabaseHelper dbHelper, string cleanGstin)
        {
            try
            {
                string safeGstin = cleanGstin.Replace("'", "");
                string bpQ = $@"
                    SELECT DISTINCT TOP 5 T0.""CardCode"", T0.""CardName"", T0.""CardType""
                    FROM ""OCRD"" T0
                    INNER JOIN ""CRD1"" T1 ON T0.""CardCode"" = T1.""CardCode""
                    WHERE UPPER(TRIM(IFNULL(T1.""GSTRegnNo"", ''))) = '{safeGstin}'";
                DataTable dtBp = dbHelper.ExecuteQuery(bpQ);
                if (dtBp != null && dtBp.Rows.Count > 0)
                {
                    var matches = new List<string>();
                    foreach (DataRow row in dtBp.Rows)
                    {
                        string code = row["CardCode"]?.ToString()?.Trim() ?? "";
                        string name = row["CardName"]?.ToString()?.Trim() ?? "";
                        string ctype = row["CardType"]?.ToString()?.Trim() ?? "";
                        string typeLabel = ctype == "C" ? "Customer" : (ctype == "S" ? "Vendor" : "Lead");
                        matches.Add($"{code} - {name} ({typeLabel})");
                    }
                    return string.Join("; ", matches);
                }
            }
            catch (Exception ex)
            {
                LoggerHelper.Log($"Duplicate BP check warning: {ex.Message}");
            }
            return "";
        }

        private static void ApplyStateInfo(GstinVerifyContext ctx, GstinDetailsResult info)
        {
            string normCode = (info.StateCode ?? "").Trim().TrimStart('0');
            if (string.IsNullOrEmpty(normCode)) return;

            if (ctx?.SapStatesByGstCode != null && ctx.SapStatesByGstCode.TryGetValue(normCode, out var dbSt))
            {
                info.SapStateCode = dbSt.Item1;
                info.StateName = dbSt.Item2;
            }
            else if (FallbackIndiaStates.TryGetValue(normCode, out var fbSt))
            {
                info.SapStateCode = fbSt.Item1;
                info.StateName = fbSt.Item2;
            }
        }

        private static GstinDetailsResult ParseGstinResponse(string requestedGstin, string rawJson)
        {
            var result = new GstinDetailsResult
            {
                Gstin = requestedGstin,
                Pan = requestedGstin.Length >= 12 ? requestedGstin.Substring(2, 10) : "",
                RawResponse = rawJson
            };

            if (string.IsNullOrWhiteSpace(rawJson))
            {
                result.Success = false;
                result.ErrorMessage = "Empty response received from CharteredInfo API.";
                return result;
            }

            try
            {
                JObject jObj = JObject.Parse(rawJson);
                string status = jObj["Status"]?.ToString() ?? jObj["status_cd"]?.ToString() ?? "";

                if (status == "0" || status.Equals("false", StringComparison.OrdinalIgnoreCase) || jObj["error"] != null)
                {
                    string errMsg = "GSTIN verification failed.";
                    if (jObj["ErrorDetails"] != null && jObj["ErrorDetails"].HasValues)
                    {
                        errMsg = jObj["ErrorDetails"][0]["ErrorMessage"]?.ToString() ?? errMsg;
                    }
                    else if (jObj["error"] != null)
                    {
                        errMsg = jObj["error"]["message"]?.ToString() ?? jObj["error"].ToString();
                    }
                    result.Success = false;
                    result.ErrorMessage = errMsg;
                    return result;
                }

                JToken dataToken = jObj["Data"];
                JObject dataObj = null;
                if (dataToken != null && dataToken.Type == JTokenType.String)
                {
                    dataObj = JObject.Parse(dataToken.ToString());
                }
                else if (dataToken != null && dataToken.Type == JTokenType.Object)
                {
                    dataObj = (JObject)dataToken;
                }
                else if (jObj["Gstin"] != null || jObj["LegalName"] != null)
                {
                    dataObj = jObj;
                }

                if (dataObj == null)
                {
                    result.Success = false;
                    result.ErrorMessage = "Unexpected response structure from CharteredInfo API.";
                    return result;
                }

                result.Success = true;
                result.Gstin = dataObj["Gstin"]?.ToString()?.Trim() ?? requestedGstin;
                result.Pan = result.Gstin.Length >= 12 ? result.Gstin.Substring(2, 10) : "";
                result.TradeName = dataObj["TradeName"]?.ToString()?.Trim() ?? "";
                result.LegalName = dataObj["LegalName"]?.ToString()?.Trim() ?? "";
                result.AddrBnm = dataObj["AddrBnm"]?.ToString()?.Trim() ?? "";
                result.AddrBno = dataObj["AddrBno"]?.ToString()?.Trim() ?? "";
                result.AddrFlno = dataObj["AddrFlno"]?.ToString()?.Trim() ?? "";
                result.AddrSt = dataObj["AddrSt"]?.ToString()?.Trim() ?? "";
                result.AddrLoc = dataObj["AddrLoc"]?.ToString()?.Trim() ?? "";
                result.StateCode = dataObj["StateCode"]?.ToString()?.Trim() ?? "";
                if (result.StateCode.Length == 1) result.StateCode = "0" + result.StateCode;
                result.Pincode = dataObj["AddrPncd"]?.ToString()?.Trim() ?? "";
                result.TaxpayerType = dataObj["TxpType"]?.ToString()?.Trim() ?? "";
                result.TaxpayerTypeDesc = MapTaxpayerType(result.TaxpayerType);
                var sapGstType = MapSapGstType(result.TaxpayerType);
                result.SapGstTypeCode = sapGstType.Item1;
                result.SapGstTypeName = sapGstType.Item2;
                result.Status = dataObj["Status"]?.ToString()?.Trim() ?? "";
                result.StatusDesc = MapStatus(result.Status);
                result.BlockStatus = dataObj["BlkStatus"]?.ToString()?.Trim() ?? "";
                result.BlockStatusDesc = MapBlockStatus(result.BlockStatus);
                result.RegistrationDate = dataObj["DtReg"]?.ToString()?.Trim() ?? "";
                result.DeregistrationDate = dataObj["DtDReg"]?.ToString()?.Trim() ?? "";

                var addrParts = new List<string>();
                if (!string.IsNullOrWhiteSpace(result.AddrBno)) addrParts.Add(result.AddrBno);
                if (!string.IsNullOrWhiteSpace(result.AddrFlno)) addrParts.Add(result.AddrFlno);
                if (!string.IsNullOrWhiteSpace(result.AddrBnm)) addrParts.Add(result.AddrBnm);
                if (!string.IsNullOrWhiteSpace(result.AddrSt)) addrParts.Add(result.AddrSt);
                if (!string.IsNullOrWhiteSpace(result.AddrLoc)) addrParts.Add(result.AddrLoc);
                if (!string.IsNullOrWhiteSpace(result.Pincode)) addrParts.Add("PIN: " + result.Pincode);
                result.FullAddress = string.Join(", ", addrParts);

                return result;
            }
            catch (Exception ex)
            {
                result.Success = false;
                result.ErrorMessage = "Failed to parse CharteredInfo response: " + ex.Message;
                return result;
            }
        }

        /// <summary>
        /// Maps NIC TxpType to SAP B1 India BoGSTRegnTypeEnum values:
        /// 1 = Regular/TDS/ISD, 2 = Casual Taxable Person, 3 = Composition Levy,
        /// 4 = Government Department or PSU, 5 = Non Resident Taxable Person, 6 = UN Agency or Embassy
        /// </summary>
        private static Tuple<int, string> MapSapGstType(string txpType)
        {
            switch ((txpType ?? "").Trim().ToUpperInvariant())
            {
                case "CAS":
                case "CTP":
                    return Tuple.Create(2, "Casual Taxable Person");
                case "CMP":
                case "COMP":
                    return Tuple.Create(3, "Composition Levy");
                case "GOV":
                case "PSU":
                    return Tuple.Create(4, "Government Department or PSU");
                case "NRTP":
                case "NR":
                    return Tuple.Create(5, "Non Resident Taxable Person");
                case "UN":
                case "EMB":
                case "OIDAR":
                    return Tuple.Create(6, "UN Agency or Embassy");
                case "REG":
                case "TDS":
                case "TCS":
                case "ISD":
                case "SEZ":
                case "SEZU":
                case "SEZD":
                default:
                    return Tuple.Create(1, "Regular/TDS/ISD");
            }
        }

        private static string MapStatus(string code)
        {
            switch ((code ?? "").ToUpperInvariant())
            {
                case "ACT": return "Active (ACT)";
                case "CNL": return "Cancelled (CNL)";
                case "INA": return "Inactive (INA)";
                case "PRO": return "Provisional (PRO)";
                case "SUS": return "Suspended (SUS)";
                default: return string.IsNullOrEmpty(code) ? "Unknown" : code;
            }
        }

        private static string MapTaxpayerType(string code)
        {
            switch ((code ?? "").ToUpperInvariant())
            {
                case "REG": return "Regular (REG)";
                case "CMP":
                case "COMP": return "Composition (CMP)";
                case "SEZ": return "SEZ Unit (SEZ)";
                case "SEZU": return "SEZ Unit (SEZU)";
                case "SEZD": return "SEZ Developer (SEZD)";
                case "ISD": return "Input Service Distributor (ISD)";
                case "CAS":
                case "CTP": return "Casual Taxable Person (CAS)";
                case "NRTP": return "Non-Resident Taxable Person (NRTP)";
                case "TDS": return "Tax Deductor (TDS)";
                case "TCS": return "Tax Collector (TCS)";
                default: return string.IsNullOrEmpty(code) ? "-" : code;
            }
        }

        private static string MapBlockStatus(string code)
        {
            switch ((code ?? "").ToUpperInvariant())
            {
                case "U": return "Unblocked (U)";
                case "B": return "Blocked for E-Way Bill (B)";
                default: return string.IsNullOrEmpty(code) ? "-" : code;
            }
        }
    }
}

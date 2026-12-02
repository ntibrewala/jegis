using System;
using System.Collections.Generic;
using System.Data;
using System.Text.RegularExpressions;
using GIS.Framework.Helpers;
using GIS.Framework.Interfaces;
using Newtonsoft.Json.Linq;

namespace GIS.Framework
{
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

        public static GstinDetailsResult VerifyGstin(IDatabaseHelper dbHelper, string rawGstin)
        {
            string gstin = (rawGstin ?? "").Trim().ToUpperInvariant();
            LoggerHelper.Log($"--- STARTING GSTIN VERIFICATION FOR: {gstin} ---");

            if (string.IsNullOrEmpty(gstin))
            {
                return new GstinDetailsResult { Success = false, ErrorMessage = "Please enter a GSTIN before clicking Verify GST." };
            }

            if (!GstinRegex.IsMatch(gstin))
            {
                return new GstinDetailsResult
                {
                    Success = false,
                    Gstin = gstin,
                    ErrorMessage = $"Invalid GSTIN format: '{gstin}'. A valid GSTIN must be 15 characters (e.g., 36AFHFS8342B1ZZ)."
                };
            }

            try
            {
                // 1. Resolve CharteredInfo credentials (prefers any branch with a live cached token)
                var credentials = CredentialManager.GetDefaultCredentials(dbHelper);

                // 2. Acquire valid AuthToken
                var tokenResponse = AuthHelper.GetAuthTokenForCredentialsSync(dbHelper, credentials, forceRefresh: false);
                string authToken = tokenResponse?.Data?.AuthToken;
                if (string.IsNullOrEmpty(authToken))
                {
                    return new GstinDetailsResult { Success = false, Gstin = gstin, ErrorMessage = "Failed to acquire CharteredInfo AuthToken." };
                }

                // 3. Resolve lookup base URL from @GIS_EI_OAPI (or fallback to verified v1.04 endpoint)
                string baseUrl = DEFAULT_GSTIN_LOOKUP_URL;
                try
                {
                    var dtUrl = dbHelper.ExecuteQuery("SELECT MAX(\"U_Url\") FROM \"@GIS_EI_OAPI\" WHERE \"U_Action\" = 'GetGSTINDetails'");
                    if (dtUrl != null && dtUrl.Rows.Count > 0 && dtUrl.Rows[0][0] != DBNull.Value)
                    {
                        string dbUrl = dtUrl.Rows[0][0].ToString().Trim();
                        if (!string.IsNullOrEmpty(dbUrl)) baseUrl = dbUrl;
                    }
                }
                catch { }

                if (!baseUrl.EndsWith("/")) baseUrl += "/";
                string targetUrl = baseUrl + Uri.EscapeDataString(gstin);

                // 4. Call CharteredInfo Master GSTIN API
                string apiResponse = ApiRunner.GetRequest(
                    authToken,
                    credentials.GSTIN,
                    credentials.UserName,
                    credentials.AspPassword,
                    credentials.AspId,
                    targetUrl);

                // 5. Auto-heal on GSP752 / expired AuthToken
                if (AuthHelper.IsTokenExpiredError(apiResponse))
                {
                    LoggerHelper.Log($"Token rejected (GSP752) during GSTIN verify for {credentials.GSTIN}. Refreshing token and retrying...");
                    var freshToken = AuthHelper.GetAuthTokenForCredentialsSync(dbHelper, credentials, forceRefresh: true);
                    if (!string.IsNullOrEmpty(freshToken?.Data?.AuthToken))
                    {
                        apiResponse = ApiRunner.GetRequest(
                            freshToken.Data.AuthToken,
                            credentials.GSTIN,
                            credentials.UserName,
                            credentials.AspPassword,
                            credentials.AspId,
                            targetUrl);
                    }
                }

                // 6. Parse CharteredInfo response
                var parsed = ParseGstinResponse(gstin, apiResponse);

                // 7. Enrich with SAP State Name (OCST) & Duplicate BP Check (OCRD/CRD1)
                if (parsed.Success)
                {
                    EnrichFromSap(dbHelper, parsed);
                }

                return parsed;
            }
            catch (Exception ex)
            {
                LoggerHelper.LogError("GstinVerifyEngine.VerifyGstin", ex);
                return new GstinDetailsResult
                {
                    Success = false,
                    Gstin = gstin,
                    ErrorMessage = ex.Message
                };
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

        private static void EnrichFromSap(IDatabaseHelper dbHelper, GstinDetailsResult info)
        {
            // 1. State Name from OCST
            try
            {
                if (!string.IsNullOrEmpty(info.StateCode))
                {
                    string stQ = $"SELECT TOP 1 \"Code\", \"Name\" FROM \"OCST\" WHERE \"GSTCode\" = '{info.StateCode.Replace("'", "")}' AND \"Country\" = 'IN'";
                    DataTable dtSt = dbHelper.ExecuteQuery(stQ);
                    if (dtSt != null && dtSt.Rows.Count > 0)
                    {
                        info.SapStateCode = dtSt.Rows[0]["Code"]?.ToString()?.Trim() ?? "";
                        info.StateName = dtSt.Rows[0]["Name"]?.ToString()?.Trim() ?? "";
                    }
                }
            }
            catch (Exception ex)
            {
                LoggerHelper.Log($"OCST lookup warning during GSTIN verify: {ex.Message}");
            }

            // 2. Duplicate BP check in SAP (OCRD + CRD1)
            try
            {
                string safeGstin = info.Gstin.Replace("'", "");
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
                    info.ExistingSapBpSummary = string.Join("; ", matches);
                }
            }
            catch (Exception ex)
            {
                LoggerHelper.Log($"Duplicate BP check warning during GSTIN verify: {ex.Message}");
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
                case "CMP": return "Composition (CMP)";
                case "SEZ": return "SEZ Unit (SEZ)";
                case "SEZU": return "SEZ Unit (SEZU)";
                case "SEZD": return "SEZ Developer (SEZD)";
                case "ISD": return "Input Service Distributor (ISD)";
                case "CAS": return "Casual Taxable Person (CAS)";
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

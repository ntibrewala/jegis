using System;
using System.Collections.Generic;
using System.Data;
using GIS.Framework.Helpers;
using SAPbouiCOM;

namespace GIS.AddOn
{
    internal static class InvoicePrintBlocker
    {
        // SAP Business One Menu UIDs for Print, Print Preview, Print Sequence, Export PDF/Word, and Send Email
        private static readonly HashSet<string> BlockedMenuUids = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "519",  // Print Preview
            "520",  // Print
            "522",  // Print Sequence
            "7176", // Export to PDF
            "7177", // Export to MS Word
            "6659"  // Send E-Mail
        };

        public static void HandleMenuEvent(
            SAPbouiCOM.Application oApplication,
            SAPbobsCOM.Company oCompany,
            ref SAPbouiCOM.MenuEvent pVal,
            out bool BubbleEvent,
            bool requireEInvoice)
        {
            BubbleEvent = true;

            if (!pVal.BeforeAction || !BlockedMenuUids.Contains(pVal.MenuUID))
            {
                return;
            }

            try
            {
                SAPbouiCOM.Form activeForm = null;
                try { activeForm = oApplication.Forms.ActiveForm; } catch { return; }

                if (activeForm == null || activeForm.TypeEx != "133")
                {
                    return; // Only enforce on A/R Invoice (Form 133)
                }

                string docEntry = "";
                try
                {
                    docEntry = activeForm.DataSources.DBDataSources.Item("OINV").GetValue("DocEntry", 0).Trim();
                }
                catch { return; }

                if (string.IsNullOrEmpty(docEntry) || !int.TryParse(docEntry, out int docEntryInt))
                {
                    return; // Unsaved / Find mode
                }

                // Read live status from HANA OINV (avoids stale form cache immediately after generating EWB/IRN)
                var dbHelper = new DatabaseHelper(oCompany);
                string sql = $@"
                    SELECT TOP 1
                        IFNULL(N.""SeriesName"", '') || '/' || CAST(T0.""DocNum"" AS VARCHAR(20)) AS ""InvNo"",
                        IFNULL(T0.""DocType"", 'I') AS ""DocType"",
                        IFNULL(T0.""CANCELED"", 'N') AS ""CANCELED"",
                        IFNULL(TRIM(T0.""U_IRN""), '') AS ""U_IRN"",
                        IFNULL(TRIM(T0.""U_ewayBNo""), '') AS ""U_ewayBNo"",
                        IFNULL(TRIM(T12.""BpGSTN""), '') AS ""BpGSTN"",
                        IFNULL(TRIM(T12.""CountryS""), 'IN') AS ""CountryS""
                    FROM ""OINV"" T0
                    LEFT JOIN ""NNM1"" N ON T0.""Series"" = N.""Series""
                    LEFT JOIN ""INV12"" T12 ON T0.""DocEntry"" = T12.""DocEntry""
                    WHERE T0.""DocEntry"" = {docEntryInt}";

                DataTable dt = dbHelper.ExecuteQuery(sql);
                if (dt == null || dt.Rows.Count == 0)
                {
                    return;
                }

                DataRow row = dt.Rows[0];
                string invNo = row["InvNo"]?.ToString()?.Trim() ?? docEntry;
                string docType = row["DocType"]?.ToString()?.Trim() ?? "I";
                string canceled = row["CANCELED"]?.ToString()?.Trim() ?? "N";
                string irn = row["U_IRN"]?.ToString()?.Trim() ?? "";
                string ewbNo = row["U_ewayBNo"]?.ToString()?.Trim() ?? "";
                string bpGstin = row["BpGSTN"]?.ToString()?.Trim() ?? "";
                string countryS = row["CountryS"]?.ToString()?.Trim() ?? "IN";

                // Always allow printing cancelled / cancellation documents
                if (!string.Equals(canceled, "N", StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                bool isGoods = string.Equals(docType, "I", StringComparison.OrdinalIgnoreCase);
                bool isB2BOrExport = !string.IsNullOrEmpty(bpGstin) || !string.Equals(countryS, "IN", StringComparison.OrdinalIgnoreCase);

                bool missingEwb = isGoods && (string.IsNullOrEmpty(ewbNo) || ewbNo.IndexOf("CANCEL", StringComparison.OrdinalIgnoreCase) >= 0);
                bool missingIrn = requireEInvoice && isB2BOrExport && (string.IsNullOrEmpty(irn) || irn.IndexOf("CANCEL", StringComparison.OrdinalIgnoreCase) >= 0);

                if (missingIrn || missingEwb)
                {
                    BubbleEvent = false;

                    string missingWhat = (missingIrn && missingEwb)
                        ? "E-Invoice (U_IRN) and E-Way Bill (U_ewayBNo)"
                        : (missingIrn ? "E-Invoice (U_IRN)" : "E-Way Bill (U_ewayBNo)");

                    string msg = $"Cannot print or export A/R Invoice {invNo}: Missing active {missingWhat}. Please generate it first.";
                    LoggerHelper.Log($"[PrintBlocker] Blocked MenuUID={pVal.MenuUID} on OINV DocEntry={docEntryInt} ({invNo}): {missingWhat}");

                    oApplication.StatusBar.SetText(msg, BoMessageTime.bmt_Long, BoStatusBarMessageType.smt_Error);
                    oApplication.MessageBox(msg, 1, "OK", "", "");
                }
            }
            catch (Exception ex)
            {
                LoggerHelper.LogError("InvoicePrintBlocker.HandleMenuEvent", ex);
            }
        }
    }
}

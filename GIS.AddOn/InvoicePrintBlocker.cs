using System;
using System.Collections.Generic;
using System.Data;
using GIS.Framework.Helpers;
using SAPbouiCOM;

namespace GIS.AddOn
{
    internal static class InvoicePrintBlocker
    {
        // Cutoff date: enforce on invoices dated on or after 1 Dec 2026
        private const string CUTOFF_DATE = "2026-12-01";

        // SAP Business One Menu UIDs for Print, Preview, Preview Layouts, Print Layouts, Export PDF/Word, and Send Email
        private static readonly HashSet<string> BlockedMenuUids = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "519",  // Print Preview
            "520",  // Print
            "521",  // Print Layout Designer / Layouts
            "522",  // Print Sequence
            "523",  // Preview External Crystal Reports
            "524",  // Print External Crystal Reports
            "525",  // Preview Layouts... (Select Layout and Preview)
            "526",  // Print Layouts...
            "7176", // Export to PDF
            "7177", // Export to MS Word
            "6659", // Send E-Mail
            "6660", // Send E-Mail (Layout)
            "6661"  // Send E-Mail (Attachment)
        };

        /// <summary>
        /// LAYER 1 (Add-On UI Guard): Before adding a new A/R Invoice (Form 133, Add mode),
        /// check company-wide across ALL series and branches for any active invoice (>= 2026-12-01)
        /// missing active E-Invoice (U_IRN) and/or E-Way Bill (U_ewayBNo). No bypass.
        /// </summary>
        public static void HandleBeforeAddInvoice(
            SAPbouiCOM.Application oApplication,
            SAPbobsCOM.Company oCompany,
            SAPbouiCOM.Form oForm,
            ref bool BubbleEvent,
            bool requireEInvoice)
        {
            try
            {
                if (oForm == null || oForm.TypeEx != "133" || oForm.Mode != BoFormMode.fm_ADD_MODE)
                {
                    return;
                }

                // Never block A/R Invoice - Cancellation documents
                try
                {
                    if (!string.IsNullOrEmpty(oForm.Title) &&
                        oForm.Title.IndexOf("Cancel", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        return;
                    }
                    string canceledFlag = oForm.DataSources.DBDataSources.Item("OINV").GetValue("CANCELED", 0).Trim();
                    if (!string.IsNullOrEmpty(canceledFlag) &&
                        !string.Equals(canceledFlag, "N", StringComparison.OrdinalIgnoreCase))
                    {
                        return;
                    }
                }
                catch { }

                var dbHelper = new DatabaseHelper(oCompany);
                string sql;
                if (requireEInvoice)
                {
                    sql = $@"
                        SELECT TOP 1
                            IFNULL(N.""SeriesName"", '') || '/' || CAST(T0.""DocNum"" AS VARCHAR(20)) AS ""InvNo"",
                            TO_VARCHAR(T0.""DocDate"", 'DD-MM-YYYY') AS ""DocDate"",
                            CASE
                                WHEN ((IFNULL(TRIM(T12.""BpGSTN""), '') <> '' OR IFNULL(TRIM(T12.""CountryS""), 'IN') <> 'IN')
                                      AND (IFNULL(TRIM(T0.""U_IRN""), '') = '' OR UPPER(T0.""U_IRN"") LIKE '%CANCEL%'))
                                 AND (T0.""DocType"" = 'I'
                                      AND (IFNULL(TRIM(T0.""U_ewayBNo""), '') = '' OR UPPER(T0.""U_ewayBNo"") LIKE '%CANCEL%'))
                                    THEN 'E-Invoice (U_IRN) and E-Way Bill (U_ewayBNo)'
                                WHEN ((IFNULL(TRIM(T12.""BpGSTN""), '') <> '' OR IFNULL(TRIM(T12.""CountryS""), 'IN') <> 'IN')
                                      AND (IFNULL(TRIM(T0.""U_IRN""), '') = '' OR UPPER(T0.""U_IRN"") LIKE '%CANCEL%'))
                                    THEN 'E-Invoice (U_IRN)'
                                ELSE 'E-Way Bill (U_ewayBNo)'
                            END AS ""MissingReason""
                        FROM ""OINV"" T0
                        LEFT JOIN ""NNM1"" N ON T0.""Series"" = N.""Series""
                        LEFT JOIN ""INV12"" T12 ON T0.""DocEntry"" = T12.""DocEntry""
                        WHERE T0.""CANCELED"" = 'N'
                          AND T0.""DocDate"" >= TO_DATE('{CUTOFF_DATE}', 'YYYY-MM-DD')
                          AND (
                                ((IFNULL(TRIM(T12.""BpGSTN""), '') <> '' OR IFNULL(TRIM(T12.""CountryS""), 'IN') <> 'IN')
                                 AND (IFNULL(TRIM(T0.""U_IRN""), '') = '' OR UPPER(T0.""U_IRN"") LIKE '%CANCEL%'))
                                OR
                                (T0.""DocType"" = 'I'
                                 AND (IFNULL(TRIM(T0.""U_ewayBNo""), '') = '' OR UPPER(T0.""U_ewayBNo"") LIKE '%CANCEL%'))
                              )
                        ORDER BY T0.""DocEntry"" DESC";
                }
                else
                {
                    sql = $@"
                        SELECT TOP 1
                            IFNULL(N.""SeriesName"", '') || '/' || CAST(T0.""DocNum"" AS VARCHAR(20)) AS ""InvNo"",
                            TO_VARCHAR(T0.""DocDate"", 'DD-MM-YYYY') AS ""DocDate"",
                            'E-Way Bill (U_ewayBNo)' AS ""MissingReason""
                        FROM ""OINV"" T0
                        LEFT JOIN ""NNM1"" N ON T0.""Series"" = N.""Series""
                        WHERE T0.""CANCELED"" = 'N'
                          AND T0.""DocType"" = 'I'
                          AND T0.""DocDate"" >= TO_DATE('{CUTOFF_DATE}', 'YYYY-MM-DD')
                          AND (IFNULL(TRIM(T0.""U_ewayBNo""), '') = '' OR UPPER(T0.""U_ewayBNo"") LIKE '%CANCEL%')
                        ORDER BY T0.""DocEntry"" DESC";
                }

                System.Data.DataTable dt = dbHelper.ExecuteQuery(sql);
                if (dt != null && dt.Rows.Count > 0)
                {
                    DataRow row = dt.Rows[0];
                    string invNo = row["InvNo"]?.ToString()?.Trim() ?? "";
                    string docDt = row["DocDate"]?.ToString()?.Trim() ?? "";
                    string reason = row["MissingReason"]?.ToString()?.Trim() ?? "E-Way Bill / E-Invoice";

                    BubbleEvent = false;
                    string msg = $"Cannot create new A/R Invoice: Invoice {invNo} (Date: {docDt}) is missing active {reason}. Please generate it or cancel that invoice first.";
                    LoggerHelper.Log($"[InvoiceBlocker] Blocked adding new A/R Invoice due to pending {invNo} ({docDt}): {reason}");

                    oApplication.StatusBar.SetText(msg, BoMessageTime.bmt_Long, BoStatusBarMessageType.smt_Error);
                    oApplication.MessageBox(msg, 1, "OK", "", "");
                }
            }
            catch (Exception ex)
            {
                LoggerHelper.LogError("InvoicePrintBlocker.HandleBeforeAddInvoice", ex);
            }
        }

        /// <summary>
        /// LAYER 2A (MenuEvent): Intercepts Print, Preview, Preview Layouts, Print Layouts, Export PDF/Word, and Email
        /// by both MenuUID and Menu Caption (catches Select Layout and Preview across all SAP B1 versions).
        /// </summary>
        public static void HandleMenuEvent(
            SAPbouiCOM.Application oApplication,
            SAPbobsCOM.Company oCompany,
            ref SAPbouiCOM.MenuEvent pVal,
            out bool BubbleEvent,
            bool requireEInvoice)
        {
            BubbleEvent = true;

            if (!pVal.BeforeAction)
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

                bool isPrintMenu = BlockedMenuUids.Contains(pVal.MenuUID);
                if (!isPrintMenu)
                {
                    // Dynamic fallback: inspect menu text so "Select Layout and Preview", "Preview Layouts...", etc. are always caught
                    try
                    {
                        string menuCaption = oApplication.Menus.Item(pVal.MenuUID).String ?? "";
                        if (menuCaption.IndexOf("Preview", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            menuCaption.IndexOf("Print", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            menuCaption.IndexOf("Layout", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            menuCaption.IndexOf("PDF", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            isPrintMenu = true;
                        }
                    }
                    catch { }
                }

                if (!isPrintMenu)
                {
                    return;
                }

                ValidateAndBlockPrintOnForm(oApplication, oCompany, activeForm, $"MenuUID={pVal.MenuUID}", ref BubbleEvent, requireEInvoice);
            }
            catch (Exception ex)
            {
                LoggerHelper.LogError("InvoicePrintBlocker.HandleMenuEvent", ex);
            }
        }

        /// <summary>
        /// LAYER 2B (PrintEvent): Catches direct print & layout selection print/preview events.
        /// </summary>
        public static void HandlePrintEvent(
            SAPbouiCOM.Application oApplication,
            SAPbobsCOM.Company oCompany,
            ref SAPbouiCOM.PrintEventInfo eventInfo,
            out bool BubbleEvent,
            bool requireEInvoice)
        {
            BubbleEvent = true;
            if (!eventInfo.BeforeAction) return;

            try
            {
                SAPbouiCOM.Form targetForm = ResolveInvoiceForm(oApplication, eventInfo.FormUID);
                if (targetForm == null) return;

                ValidateAndBlockPrintOnForm(oApplication, oCompany, targetForm, "PrintEvent", ref BubbleEvent, requireEInvoice);
            }
            catch (Exception ex)
            {
                LoggerHelper.LogError("InvoicePrintBlocker.HandlePrintEvent", ex);
            }
        }

        /// <summary>
        /// LAYER 2C (ReportDataEvent): Catches Crystal Report & PLD Preview/Print data load (including Select Layout & Preview).
        /// </summary>
        public static void HandleReportDataEvent(
            SAPbouiCOM.Application oApplication,
            SAPbobsCOM.Company oCompany,
            ref SAPbouiCOM.ReportDataInfo eventInfo,
            out bool BubbleEvent,
            bool requireEInvoice)
        {
            BubbleEvent = true;
            if (!eventInfo.BeforeAction) return;

            try
            {
                SAPbouiCOM.Form targetForm = ResolveInvoiceForm(oApplication, eventInfo.FormUID);
                if (targetForm == null) return;

                ValidateAndBlockPrintOnForm(oApplication, oCompany, targetForm, "ReportDataEvent", ref BubbleEvent, requireEInvoice);
            }
            catch (Exception ex)
            {
                LoggerHelper.LogError("InvoicePrintBlocker.HandleReportDataEvent", ex);
            }
        }

        private static SAPbouiCOM.Form ResolveInvoiceForm(SAPbouiCOM.Application oApplication, string formUid)
        {
            try
            {
                if (!string.IsNullOrEmpty(formUid))
                {
                    SAPbouiCOM.Form f = oApplication.Forms.Item(formUid);
                    if (f != null && f.TypeEx == "133") return f;
                }
            }
            catch { }

            try
            {
                SAPbouiCOM.Form active = oApplication.Forms.ActiveForm;
                if (active != null && active.TypeEx == "133") return active;
            }
            catch { }

            return null;
        }

        private static void ValidateAndBlockPrintOnForm(
            SAPbouiCOM.Application oApplication,
            SAPbobsCOM.Company oCompany,
            SAPbouiCOM.Form invForm,
            string triggerSource,
            ref bool BubbleEvent,
            bool requireEInvoice)
        {
            string docEntry = "";
            try
            {
                docEntry = invForm.DataSources.DBDataSources.Item("OINV").GetValue("DocEntry", 0).Trim();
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
                    CASE WHEN T0.""DocDate"" >= TO_DATE('{CUTOFF_DATE}', 'YYYY-MM-DD') THEN 'Y' ELSE 'N' END AS ""AfterCutoff"",
                    IFNULL(TRIM(T0.""U_IRN""), '') AS ""U_IRN"",
                    IFNULL(TRIM(T0.""U_ewayBNo""), '') AS ""U_ewayBNo"",
                    IFNULL(TRIM(T12.""BpGSTN""), '') AS ""BpGSTN"",
                    IFNULL(TRIM(T12.""CountryS""), 'IN') AS ""CountryS""
                FROM ""OINV"" T0
                LEFT JOIN ""NNM1"" N ON T0.""Series"" = N.""Series""
                LEFT JOIN ""INV12"" T12 ON T0.""DocEntry"" = T12.""DocEntry""
                WHERE T0.""DocEntry"" = {docEntryInt}";

            System.Data.DataTable dt = dbHelper.ExecuteQuery(sql);
            if (dt == null || dt.Rows.Count == 0)
            {
                return;
            }

            DataRow row = dt.Rows[0];
            string invNo = row["InvNo"]?.ToString()?.Trim() ?? docEntry;
            string docType = row["DocType"]?.ToString()?.Trim() ?? "I";
            string canceled = row["CANCELED"]?.ToString()?.Trim() ?? "N";
            string afterCutoff = row["AfterCutoff"]?.ToString()?.Trim() ?? "Y";
            string irn = row["U_IRN"]?.ToString()?.Trim() ?? "";
            string ewbNo = row["U_ewayBNo"]?.ToString()?.Trim() ?? "";
            string bpGstin = row["BpGSTN"]?.ToString()?.Trim() ?? "";
            string countryS = row["CountryS"]?.ToString()?.Trim() ?? "IN";

            // Always allow printing cancelled docs or historical invoices before 2026-12-01
            if (!string.Equals(canceled, "N", StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(afterCutoff, "Y", StringComparison.OrdinalIgnoreCase))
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

                string msg = $"Cannot print or preview A/R Invoice {invNo}: Missing active {missingWhat}. Please generate it first.";
                LoggerHelper.Log($"[PrintBlocker] Blocked ({triggerSource}) on OINV DocEntry={docEntryInt} ({invNo}): {missingWhat}");

                oApplication.StatusBar.SetText(msg, BoMessageTime.bmt_Long, BoStatusBarMessageType.smt_Error);
                oApplication.MessageBox(msg, 1, "OK", "", "");
            }
        }
    }
}

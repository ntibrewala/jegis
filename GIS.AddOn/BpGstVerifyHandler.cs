using System;
using System.Drawing;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using GIS.Framework;
using GIS.Framework.Helpers;
using SAPbouiCOM;

namespace GIS.AddOn
{
    internal static class BpGstVerifyHandler
    {
        private static readonly Regex GstinFindRegex = new Regex(
            @"[0-9]{2}[A-Z]{5}[0-9]{4}[A-Z]{1}[1-9A-Z]{1}Z[0-9A-Z]{1}",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        public static void HandleVerifyClick(SAPbouiCOM.Application oApplication, SAPbobsCOM.Company oCompany, SAPbouiCOM.Form oForm)
        {
            try
            {
                // 1. Read the GSTIN currently entered on the BP Master form
                string detectedGstin = ExtractGstinFromBpForm(oForm);

                // 2. Open "Verify GST" confirmation/input dialog
                string gstinToVerify = ShowVerifyPromptDialog(detectedGstin);
                if (string.IsNullOrWhiteSpace(gstinToVerify))
                {
                    return; // User cancelled
                }

                gstinToVerify = gstinToVerify.Trim().ToUpperInvariant();

                // 3. Call CharteredInfo API via GIS.Framework
                oApplication.StatusBar.SetText(
                    $"Verifying GSTIN {gstinToVerify} with CharteredInfo GST Portal, please wait...",
                    BoMessageTime.bmt_Long,
                    BoStatusBarMessageType.smt_Warning);

                var dbHelper = new DatabaseHelper(oCompany);
                GstinDetailsResult result = GstinVerifyEngine.VerifyGstin(dbHelper, gstinToVerify);

                if (result == null || !result.Success)
                {
                    string err = result?.ErrorMessage ?? "Unknown error while verifying GSTIN.";
                    oApplication.StatusBar.SetText($"GST Verify Failed: {err}", BoMessageTime.bmt_Long, BoStatusBarMessageType.smt_Error);
                    oApplication.MessageBox($"GSTIN Verification Failed:\n\n{err}", 1, "OK", "", "");
                    return;
                }

                bool isActive = string.Equals(result.Status, "ACT", StringComparison.OrdinalIgnoreCase);
                oApplication.StatusBar.SetText(
                    $"GSTIN {result.Gstin} verified via CharteredInfo — Status: {result.StatusDesc}",
                    BoMessageTime.bmt_Short,
                    isActive ? BoStatusBarMessageType.smt_Success : BoStatusBarMessageType.smt_Warning);

                // 4. Display full fetched GST details dialog
                ShowGstinDetailsDialog(result);
            }
            catch (Exception ex)
            {
                LoggerHelper.LogError("BpGstVerifyHandler.HandleVerifyClick", ex);
                oApplication?.StatusBar?.SetText($"Verify GST Error: {ex.Message}", BoMessageTime.bmt_Long, BoStatusBarMessageType.smt_Error);
            }
        }

        private static string ExtractGstinFromBpForm(SAPbouiCOM.Form oForm)
        {
            // Method 1: Standalone EditText bound to CRD1.GSTRegnNo
            try
            {
                for (int i = 0; i < oForm.Items.Count; i++)
                {
                    Item itm = oForm.Items.Item(i);
                    if (itm.Type == BoFormItemTypes.it_EDIT)
                    {
                        try
                        {
                            EditText et = (EditText)itm.Specific;
                            if (et.DataBind != null && et.DataBind.DataBound &&
                                string.Equals(et.DataBind.TableName, "CRD1", StringComparison.OrdinalIgnoreCase) &&
                                string.Equals(et.DataBind.Alias, "GSTRegnNo", StringComparison.OrdinalIgnoreCase))
                            {
                                string val = (et.Value ?? "").Trim();
                                if (!string.IsNullOrEmpty(val)) return val;
                            }
                        }
                        catch { }
                    }
                }
            }
            catch { }

            // Method 2: Addresses Matrix 178 (vertical label/value grid OR GSTRegnNo column)
            try
            {
                Matrix oMtx178 = (Matrix)oForm.Items.Item("178").Specific;

                // 2a. Check if any column is directly bound to GSTRegnNo
                for (int c = 0; c < oMtx178.Columns.Count; c++)
                {
                    try
                    {
                        Column col = oMtx178.Columns.Item(c);
                        if (col.DataBind != null && col.DataBind.DataBound &&
                            string.Equals(col.DataBind.Alias, "GSTRegnNo", StringComparison.OrdinalIgnoreCase))
                        {
                            int selRow = oMtx178.GetNextSelectedRow(0, BoOrderType.ot_RowOrder);
                            if (selRow > 0 && selRow <= oMtx178.VisualRowCount)
                            {
                                string v = (((EditText)col.Cells.Item(selRow).Specific).Value ?? "").Trim();
                                if (!string.IsNullOrEmpty(v)) return v;
                            }
                            for (int r = 1; r <= oMtx178.VisualRowCount; r++)
                            {
                                string v = (((EditText)col.Cells.Item(r).Specific).Value ?? "").Trim();
                                if (!string.IsNullOrEmpty(v)) return v;
                            }
                        }
                    }
                    catch { }
                }

                // 2b. Vertical property-grid scan (Col 0 = field label like "GSTIN", Col 1 = value)
                if (oMtx178.Columns.Count >= 2)
                {
                    for (int r = 1; r <= oMtx178.VisualRowCount; r++)
                    {
                        try
                        {
                            string lbl = (((EditText)oMtx178.Columns.Item(0).Cells.Item(r).Specific).Value ?? "").Trim();
                            string val = (((EditText)oMtx178.Columns.Item(1).Cells.Item(r).Specific).Value ?? "").Trim();

                            if (!string.IsNullOrEmpty(lbl) &&
                                (lbl.IndexOf("GSTIN", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                 lbl.IndexOf("GST Reg", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                 lbl.IndexOf("GST No", StringComparison.OrdinalIgnoreCase) >= 0))
                            {
                                if (!string.IsNullOrEmpty(val)) return val;
                            }
                        }
                        catch { }
                    }

                    // 2c. Pattern fallback inside Matrix 178 values
                    for (int r = 1; r <= oMtx178.VisualRowCount; r++)
                    {
                        try
                        {
                            string val = (((EditText)oMtx178.Columns.Item(1).Cells.Item(r).Specific).Value ?? "").Trim();
                            if (val.Length == 15 && GstinFindRegex.IsMatch(val)) return val;
                        }
                        catch { }
                    }
                }
            }
            catch { }

            // Method 3: CRD1 DBDataSource (active offset first, then scan rows)
            try
            {
                DBDataSource crd1 = oForm.DataSources.DBDataSources.Item("CRD1");
                if (crd1 != null && crd1.Size > 0)
                {
                    int offset = crd1.Offset;
                    if (offset >= 0 && offset < crd1.Size)
                    {
                        string activeVal = (crd1.GetValue("GSTRegnNo", offset) ?? "").Trim();
                        if (!string.IsNullOrEmpty(activeVal)) return activeVal;
                    }
                    for (int i = 0; i < crd1.Size; i++)
                    {
                        string v = (crd1.GetValue("GSTRegnNo", i) ?? "").Trim();
                        if (!string.IsNullOrEmpty(v)) return v;
                    }
                }
            }
            catch { }

            return "";
        }

        private static string ShowVerifyPromptDialog(string initialGstin)
        {
            string result = null;
            Thread t = new Thread(() =>
            {
                using (System.Windows.Forms.Form prompt = new System.Windows.Forms.Form())
                {
                    prompt.Text = "Verify GST";
                    prompt.Width = 440;
                    prompt.Height = 200;
                    prompt.FormBorderStyle = FormBorderStyle.FixedDialog;
                    prompt.StartPosition = FormStartPosition.CenterScreen;
                    prompt.TopMost = true;
                    prompt.MaximizeBox = false;
                    prompt.MinimizeBox = false;
                    prompt.BackColor = Color.White;

                    Label lblTitle = new Label
                    {
                        Left = 20,
                        Top = 18,
                        Width = 390,
                        Height = 36,
                        Text = "Verify GSTIN with CharteredInfo GST Portal.\nConfirm or enter the 15-character GSTIN below:",
                        Font = new Font("Segoe UI", 9.5f, FontStyle.Regular)
                    };

                    TextBox txtGstin = new TextBox
                    {
                        Left = 20,
                        Top = 64,
                        Width = 385,
                        Font = new Font("Consolas", 12f, FontStyle.Bold),
                        MaxLength = 15,
                        CharacterCasing = CharacterCasing.Upper,
                        Text = (initialGstin ?? "").Trim().ToUpperInvariant()
                    };

                    System.Windows.Forms.Button btnVerify = new System.Windows.Forms.Button
                    {
                        Text = "Verify GST",
                        Left = 215,
                        Top = 112,
                        Width = 95,
                        Height = 30,
                        DialogResult = DialogResult.OK,
                        BackColor = Color.FromArgb(0, 102, 204),
                        ForeColor = Color.White,
                        FlatStyle = FlatStyle.Flat,
                        Font = new Font("Segoe UI", 9f, FontStyle.Bold)
                    };

                    System.Windows.Forms.Button btnCancel = new System.Windows.Forms.Button
                    {
                        Text = "Cancel",
                        Left = 320,
                        Top = 112,
                        Width = 85,
                        Height = 30,
                        DialogResult = DialogResult.Cancel,
                        Font = new Font("Segoe UI", 9f)
                    };

                    prompt.Controls.Add(lblTitle);
                    prompt.Controls.Add(txtGstin);
                    prompt.Controls.Add(btnVerify);
                    prompt.Controls.Add(btnCancel);
                    prompt.AcceptButton = btnVerify;
                    prompt.CancelButton = btnCancel;

                    if (prompt.ShowDialog() == DialogResult.OK)
                    {
                        result = txtGstin.Text?.Trim();
                    }
                }
            });
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            t.Join();
            return result;
        }

        private static void ShowGstinDetailsDialog(GstinDetailsResult info)
        {
            Thread t = new Thread(() =>
            {
                using (System.Windows.Forms.Form dlg = new System.Windows.Forms.Form())
                {
                    bool isActive = string.Equals(info.Status, "ACT", StringComparison.OrdinalIgnoreCase);
                    bool isBlocked = string.Equals(info.BlockStatus, "B", StringComparison.OrdinalIgnoreCase);
                    bool hasExistingBp = !string.IsNullOrWhiteSpace(info.ExistingSapBpSummary);

                    dlg.Text = $"GSTIN Verification Details — {info.Gstin}";
                    dlg.Width = 620;
                    dlg.Height = hasExistingBp ? 610 : 570;
                    dlg.FormBorderStyle = FormBorderStyle.FixedDialog;
                    dlg.StartPosition = FormStartPosition.CenterScreen;
                    dlg.TopMost = true;
                    dlg.MaximizeBox = false;
                    dlg.MinimizeBox = false;
                    dlg.BackColor = Color.White;

                    // 1. Top Status Banner
                    Panel banner = new Panel
                    {
                        Left = 0,
                        Top = 0,
                        Width = dlg.ClientSize.Width,
                        Height = 52,
                        BackColor = isActive ? Color.FromArgb(232, 245, 233) : Color.FromArgb(255, 235, 238)
                    };
                    string bannerText = isActive
                        ? $"GSTIN VERIFIED — {info.StatusDesc}"
                        : $"WARNING: GSTIN STATUS IS {info.StatusDesc.ToUpperInvariant()}";
                    if (isBlocked) bannerText += "  |  E-WAY BILL BLOCKED";

                    Label lblBanner = new Label
                    {
                        Left = 18,
                        Top = 14,
                        Width = 570,
                        Height = 26,
                        Text = bannerText,
                        ForeColor = isActive && !isBlocked ? Color.FromArgb(27, 94, 32) : Color.FromArgb(183, 28, 28),
                        Font = new Font("Segoe UI", 11f, FontStyle.Bold)
                    };
                    banner.Controls.Add(lblBanner);
                    dlg.Controls.Add(banner);

                    int y = 62;

                    // 2. Duplicate SAP BP Warning Banner (if GSTIN already exists in SAP)
                    if (hasExistingBp)
                    {
                        Panel dupPanel = new Panel
                        {
                            Left = 18,
                            Top = y,
                            Width = 568,
                            Height = 36,
                            BackColor = Color.FromArgb(255, 248, 225)
                        };
                        Label lblDup = new Label
                        {
                            Left = 10,
                            Top = 9,
                            Width = 548,
                            Height = 20,
                            Text = $"Already exists in SAP BP Master: {info.ExistingSapBpSummary}",
                            ForeColor = Color.FromArgb(230, 81, 0),
                            Font = new Font("Segoe UI", 9f, FontStyle.Bold)
                        };
                        dupPanel.Controls.Add(lblDup);
                        dlg.Controls.Add(dupPanel);
                        y += 44;
                    }

                    // Helper to add read-only selectable detail rows
                    Action<string, string, bool> addRow = (label, value, isBold) =>
                    {
                        Label lbl = new Label
                        {
                            Left = 18,
                            Top = y + 3,
                            Width = 155,
                            Height = 20,
                            Text = label,
                            ForeColor = Color.FromArgb(80, 80, 80),
                            Font = new Font("Segoe UI", 9f, FontStyle.Bold)
                        };
                        TextBox tb = new TextBox
                        {
                            Left = 178,
                            Top = y,
                            Width = 408,
                            Height = 22,
                            ReadOnly = true,
                            BackColor = Color.FromArgb(248, 249, 250),
                            BorderStyle = BorderStyle.FixedSingle,
                            Text = string.IsNullOrWhiteSpace(value) ? "-" : value,
                            Font = new Font("Segoe UI", 9.5f, isBold ? FontStyle.Bold : FontStyle.Regular)
                        };
                        dlg.Controls.Add(lbl);
                        dlg.Controls.Add(tb);
                        y += 28;
                    };

                    string stateDisplay = info.StateCode;
                    if (!string.IsNullOrWhiteSpace(info.StateName))
                        stateDisplay = $"{info.StateCode} - {info.StateName}" + (string.IsNullOrWhiteSpace(info.SapStateCode) ? "" : $" ({info.SapStateCode})");

                    addRow("GSTIN:", info.Gstin, true);
                    addRow("PAN:", info.Pan, false);
                    addRow("Legal Name:", info.LegalName, true);
                    addRow("Trade Name:", info.TradeName, true);
                    addRow("GST Status:", info.StatusDesc, true);
                    addRow("Taxpayer Type:", info.TaxpayerTypeDesc, false);
                    addRow("E-Way Bill Status:", info.BlockStatusDesc, isBlocked);
                    addRow("Registration Date:", info.RegistrationDate, false);
                    addRow("Cancellation Date:", info.DeregistrationDate, !string.IsNullOrWhiteSpace(info.DeregistrationDate));
                    addRow("State:", stateDisplay, false);
                    addRow("Door / Bldg / Floor:", JoinNonEmpty(", ", info.AddrBno, info.AddrFlno, info.AddrBnm), false);
                    addRow("Street:", info.AddrSt, false);
                    addRow("Locality / City:", info.AddrLoc, false);
                    addRow("Pincode:", info.Pincode, false);

                    // Full Address multiline box
                    Label lblAddr = new Label
                    {
                        Left = 18,
                        Top = y + 3,
                        Width = 155,
                        Height = 20,
                        Text = "Full Address:",
                        ForeColor = Color.FromArgb(80, 80, 80),
                        Font = new Font("Segoe UI", 9f, FontStyle.Bold)
                    };
                    TextBox txtAddr = new TextBox
                    {
                        Left = 178,
                        Top = y,
                        Width = 408,
                        Height = 52,
                        Multiline = true,
                        ReadOnly = true,
                        ScrollBars = ScrollBars.Vertical,
                        BackColor = Color.FromArgb(248, 249, 250),
                        BorderStyle = BorderStyle.FixedSingle,
                        Text = string.IsNullOrWhiteSpace(info.FullAddress) ? "-" : info.FullAddress,
                        Font = new Font("Segoe UI", 9f)
                    };
                    dlg.Controls.Add(lblAddr);
                    dlg.Controls.Add(txtAddr);
                    y += 62;

                    // Buttons
                    System.Windows.Forms.Button btnCopy = new System.Windows.Forms.Button
                    {
                        Text = "Copy Details",
                        Left = 376,
                        Top = y,
                        Width = 105,
                        Height = 30,
                        Font = new Font("Segoe UI", 9f)
                    };
                    btnCopy.Click += (s, e) =>
                    {
                        try
                        {
                            Clipboard.SetText(BuildCopyText(info, stateDisplay));
                            btnCopy.Text = "Copied!";
                        }
                        catch { }
                    };

                    System.Windows.Forms.Button btnClose = new System.Windows.Forms.Button
                    {
                        Text = "Close",
                        Left = 491,
                        Top = y,
                        Width = 95,
                        Height = 30,
                        DialogResult = DialogResult.OK,
                        BackColor = Color.FromArgb(0, 102, 204),
                        ForeColor = Color.White,
                        FlatStyle = FlatStyle.Flat,
                        Font = new Font("Segoe UI", 9f, FontStyle.Bold)
                    };

                    dlg.Controls.Add(btnCopy);
                    dlg.Controls.Add(btnClose);
                    dlg.AcceptButton = btnClose;
                    dlg.CancelButton = btnClose;

                    dlg.ShowDialog();
                }
            });
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            t.Join();
        }

        private static string JoinNonEmpty(string sep, params string[] parts)
        {
            var sb = new StringBuilder();
            foreach (var p in parts)
            {
                if (!string.IsNullOrWhiteSpace(p))
                {
                    if (sb.Length > 0) sb.Append(sep);
                    sb.Append(p.Trim());
                }
            }
            return sb.ToString();
        }

        private static string BuildCopyText(GstinDetailsResult info, string stateDisplay)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"GSTIN: {info.Gstin}");
            sb.AppendLine($"PAN: {info.Pan}");
            sb.AppendLine($"Status: {info.StatusDesc}");
            sb.AppendLine($"Legal Name: {info.LegalName}");
            sb.AppendLine($"Trade Name: {info.TradeName}");
            sb.AppendLine($"Taxpayer Type: {info.TaxpayerTypeDesc}");
            sb.AppendLine($"E-Way Bill Status: {info.BlockStatusDesc}");
            sb.AppendLine($"Registration Date: {info.RegistrationDate}");
            if (!string.IsNullOrWhiteSpace(info.DeregistrationDate))
                sb.AppendLine($"Cancellation Date: {info.DeregistrationDate}");
            sb.AppendLine($"State: {stateDisplay}");
            sb.AppendLine($"Address: {info.FullAddress}");
            if (!string.IsNullOrWhiteSpace(info.ExistingSapBpSummary))
                sb.AppendLine($"Existing SAP BP: {info.ExistingSapBpSummary}");
            return sb.ToString();
        }
    }
}

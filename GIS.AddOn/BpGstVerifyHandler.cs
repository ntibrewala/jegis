using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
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
                string formUid = oForm.UniqueID;

                // 1. Read GSTIN and DB credentials/OCST states on SAP main thread (fast, <20ms, zero cross-thread COM issues)
                string detectedGstin = ExtractGstinFromBpForm(oForm);
                var dbHelper = new DatabaseHelper(oCompany);
                GstinVerifyContext ctx = GstinVerifyEngine.PrepareContextOnMainThread(dbHelper, detectedGstin);

                // 2. Launch non-blocking STA dialog (NEVER call t.Join() on SAP's UI Event thread!)
                Thread uiThread = new Thread(() =>
                {
                    try
                    {
                        ShowUnifiedVerifyDialog(oApplication, oCompany, formUid, ctx, detectedGstin);
                    }
                    catch (Exception ex)
                    {
                        LoggerHelper.LogError("BpGstVerifyHandler.ShowUnifiedVerifyDialog", ex);
                        MessageBox.Show("Verify GST Error: " + ex.Message, "Verify GST", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    }
                });
                uiThread.IsBackground = true;
                uiThread.SetApartmentState(ApartmentState.STA);
                uiThread.Start();
            }
            catch (Exception ex)
            {
                LoggerHelper.LogError("BpGstVerifyHandler.HandleVerifyClick", ex);
                oApplication?.StatusBar?.SetText($"Verify GST Error: {ex.Message}", BoMessageTime.bmt_Long, BoStatusBarMessageType.smt_Error);
            }
        }

        private static string ExtractGstinFromBpForm(SAPbouiCOM.Form oForm)
        {
            // Method 1: Addresses Matrix 178 (fast direct access, ~12 rows)
            try
            {
                Matrix oMtx178 = (Matrix)oForm.Items.Item("178").Specific;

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

            // Method 2: CRD1 DBDataSource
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

        private static void ShowUnifiedVerifyDialog(
            SAPbouiCOM.Application oApplication,
            SAPbobsCOM.Company oCompany,
            string formUid,
            GstinVerifyContext ctx,
            string initialGstin)
        {
            using (System.Windows.Forms.Form dlg = new System.Windows.Forms.Form())
            {
                dlg.Text = "Verify GST — CharteredInfo GST Portal";
                dlg.Width = 650;
                dlg.Height = 655;
                dlg.FormBorderStyle = FormBorderStyle.FixedDialog;
                dlg.StartPosition = FormStartPosition.CenterScreen;
                dlg.ShowInTaskbar = true;
                dlg.Shown += (s, e) =>
                {
                    dlg.TopMost = true;
                    dlg.Activate();
                    dlg.BringToFront();
                    dlg.TopMost = false;
                };
                dlg.MaximizeBox = false;
                dlg.MinimizeBox = false;
                dlg.BackColor = Color.White;

                // Top input bar
                Label lblInput = new Label
                {
                    Left = 18,
                    Top = 16,
                    Width = 60,
                    Height = 22,
                    Text = "GSTIN:",
                    Font = new Font("Segoe UI", 9.5f, FontStyle.Bold)
                };

                TextBox txtGstin = new TextBox
                {
                    Left = 82,
                    Top = 13,
                    Width = 275,
                    Height = 28,
                    MaxLength = 15,
                    CharacterCasing = CharacterCasing.Upper,
                    Font = new Font("Consolas", 12f, FontStyle.Bold),
                    Text = (initialGstin ?? "").Trim().ToUpperInvariant()
                };

                System.Windows.Forms.Button btnVerify = new System.Windows.Forms.Button
                {
                    Text = "Verify GST",
                    Left = 370,
                    Top = 12,
                    Width = 115,
                    Height = 30,
                    BackColor = Color.FromArgb(0, 102, 204),
                    ForeColor = Color.White,
                    FlatStyle = FlatStyle.Flat,
                    Font = new Font("Segoe UI", 9.5f, FontStyle.Bold)
                };

                System.Windows.Forms.Button btnCopy = new System.Windows.Forms.Button
                {
                    Text = "Copy Text",
                    Left = 495,
                    Top = 12,
                    Width = 115,
                    Height = 30,
                    Enabled = false,
                    Font = new Font("Segoe UI", 9f)
                };

                // Status banner
                Panel banner = new Panel
                {
                    Left = 18,
                    Top = 52,
                    Width = 592,
                    Height = 40,
                    BackColor = Color.FromArgb(240, 244, 248)
                };
                Label lblBanner = new Label
                {
                    Left = 12,
                    Top = 10,
                    Width = 568,
                    Height = 22,
                    Text = "Click 'Verify GST' to fetch live details from CharteredInfo GST Portal.",
                    ForeColor = Color.FromArgb(55, 71, 79),
                    Font = new Font("Segoe UI", 9.5f, FontStyle.Bold)
                };
                banner.Controls.Add(lblBanner);

                // Duplicate SAP BP strip
                Label lblDup = new Label
                {
                    Left = 18,
                    Top = 98,
                    Width = 592,
                    Height = 22,
                    Text = string.IsNullOrWhiteSpace(ctx.ExistingSapBpSummary)
                        ? ""
                        : $"Existing SAP BP with this GSTIN: {ctx.ExistingSapBpSummary}",
                    ForeColor = Color.FromArgb(230, 81, 0),
                    Font = new Font("Segoe UI", 8.5f, FontStyle.Bold)
                };

                dlg.Controls.Add(lblInput);
                dlg.Controls.Add(txtGstin);
                dlg.Controls.Add(btnVerify);
                dlg.Controls.Add(btnCopy);
                dlg.Controls.Add(banner);
                dlg.Controls.Add(lblDup);

                int y = 124;
                Func<string, bool, TextBox> addRow = (label, isBold) =>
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
                        Width = 432,
                        Height = 22,
                        ReadOnly = true,
                        BackColor = Color.FromArgb(248, 249, 250),
                        BorderStyle = BorderStyle.FixedSingle,
                        Text = "",
                        Font = new Font("Segoe UI", 9.5f, isBold ? FontStyle.Bold : FontStyle.Regular)
                    };
                    dlg.Controls.Add(lbl);
                    dlg.Controls.Add(tb);
                    y += 28;
                    return tb;
                };

                TextBox tbGstin = addRow("GSTIN:", true);
                TextBox tbPan = addRow("PAN:", false);
                TextBox tbLegal = addRow("Legal Name:", true);
                TextBox tbTrade = addRow("Trade Name:", true);
                TextBox tbStatus = addRow("GST Status:", true);
                TextBox tbTxp = addRow("Taxpayer Type:", false);
                TextBox tbBlk = addRow("E-Way Bill Status:", false);
                TextBox tbReg = addRow("Registration Date:", false);
                TextBox tbDreg = addRow("Cancellation Date:", false);
                TextBox tbState = addRow("State:", false);
                TextBox tbDoor = addRow("Door / Bldg / Floor:", false);
                TextBox tbStreet = addRow("Street:", false);
                TextBox tbLoc = addRow("Locality / City:", false);
                TextBox tbPin = addRow("Pincode:", false);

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
                TextBox tbFullAddr = new TextBox
                {
                    Left = 178,
                    Top = y,
                    Width = 432,
                    Height = 48,
                    Multiline = true,
                    ReadOnly = true,
                    ScrollBars = ScrollBars.Vertical,
                    BackColor = Color.FromArgb(248, 249, 250),
                    BorderStyle = BorderStyle.FixedSingle,
                    Font = new Font("Segoe UI", 9f)
                };
                dlg.Controls.Add(lblAddr);
                dlg.Controls.Add(tbFullAddr);
                y += 58;

                System.Windows.Forms.Button btnCopyToSap = new System.Windows.Forms.Button
                {
                    Text = "Copy to SAP BP",
                    Left = 360,
                    Top = y,
                    Width = 145,
                    Height = 32,
                    Enabled = false,
                    BackColor = Color.FromArgb(46, 125, 50),
                    ForeColor = Color.White,
                    FlatStyle = FlatStyle.Flat,
                    Font = new Font("Segoe UI", 9.5f, FontStyle.Bold)
                };

                System.Windows.Forms.Button btnClose = new System.Windows.Forms.Button
                {
                    Text = "Close",
                    Left = 515,
                    Top = y,
                    Width = 95,
                    Height = 32,
                    DialogResult = DialogResult.Cancel,
                    Font = new Font("Segoe UI", 9f)
                };

                dlg.Controls.Add(btnCopyToSap);
                dlg.Controls.Add(btnClose);
                dlg.AcceptButton = btnVerify;
                dlg.CancelButton = btnClose;

                GstinDetailsResult lastResult = null;
                string lastStateDisplay = "";

                btnCopy.Click += (s, e) =>
                {
                    if (lastResult != null)
                    {
                        try
                        {
                            Clipboard.SetText(BuildCopyText(lastResult, lastStateDisplay));
                            btnCopy.Text = "Copied!";
                        }
                        catch { }
                    }
                };

                btnVerify.Click += async (s, e) =>
                {
                    string input = (txtGstin.Text ?? "").Trim().ToUpperInvariant();
                    btnVerify.Enabled = false;
                    btnVerify.Text = "Verifying...";
                    btnCopy.Enabled = false;
                    btnCopy.Text = "Copy Text";
                    btnCopyToSap.Enabled = false;
                    banner.BackColor = Color.FromArgb(255, 248, 225);
                    lblBanner.ForeColor = Color.FromArgb(141, 110, 99);
                    lblBanner.Text = $"Contacting CharteredInfo GST Portal for {input}...";

                    GstinDetailsResult res = await Task.Run(() => GstinVerifyEngine.VerifyGstinUsingContext(ctx, input));

                    btnVerify.Enabled = true;
                    btnVerify.Text = "Verify GST";

                    if (res == null || !res.Success)
                    {
                        banner.BackColor = Color.FromArgb(255, 235, 238);
                        lblBanner.ForeColor = Color.FromArgb(183, 28, 28);
                        lblBanner.Text = "Error: " + (res?.ErrorMessage ?? "Unknown error.");
                        return;
                    }

                    lastResult = res;
                    bool isActive = string.Equals(res.Status, "ACT", StringComparison.OrdinalIgnoreCase);
                    bool isBlocked = string.Equals(res.BlockStatus, "B", StringComparison.OrdinalIgnoreCase);

                    banner.BackColor = isActive && !isBlocked ? Color.FromArgb(232, 245, 233) : Color.FromArgb(255, 235, 238);
                    lblBanner.ForeColor = isActive && !isBlocked ? Color.FromArgb(27, 94, 32) : Color.FromArgb(183, 28, 28);
                    lblBanner.Text = (isActive ? $"GSTIN VERIFIED — {res.StatusDesc}" : $"WARNING — {res.StatusDesc.ToUpperInvariant()}")
                        + (isBlocked ? "  |  E-WAY BILL BLOCKED" : "");

                    lastStateDisplay = string.IsNullOrWhiteSpace(res.StateName)
                        ? res.StateCode
                        : res.StateName;

                    tbGstin.Text = ValOrDash(res.Gstin);
                    tbPan.Text = ValOrDash(res.Pan);
                    tbLegal.Text = ValOrDash(res.LegalName);
                    tbTrade.Text = ValOrDash(res.TradeName);
                    tbStatus.Text = ValOrDash(res.StatusDesc);
                    tbTxp.Text = ValOrDash($"{res.TaxpayerTypeDesc}  ->  SAP: {res.SapGstTypeName}");
                    tbBlk.Text = ValOrDash(res.BlockStatusDesc);
                    tbReg.Text = ValOrDash(res.RegistrationDate);
                    tbDreg.Text = ValOrDash(res.DeregistrationDate);
                    tbState.Text = ValOrDash(lastStateDisplay);
                    tbDoor.Text = ValOrDash(JoinNonEmpty(", ", res.AddrBno, res.AddrFlno, res.AddrBnm));
                    tbStreet.Text = ValOrDash(res.AddrSt);
                    tbLoc.Text = ValOrDash(res.AddrLoc);
                    tbPin.Text = ValOrDash(res.Pincode);
                    tbFullAddr.Text = ValOrDash(res.FullAddress);
                    btnCopy.Enabled = true;
                    btnCopyToSap.Enabled = true;
                };

                btnCopyToSap.Click += async (s, e) =>
                {
                    if (lastResult == null || !lastResult.Success) return;

                    btnCopyToSap.Enabled = false;
                    btnCopyToSap.Text = "Saving...";
                    banner.BackColor = Color.FromArgb(255, 248, 225);
                    lblBanner.ForeColor = Color.FromArgb(141, 110, 99);
                    lblBanner.Text = "Copying verified GST details into SAP Business Partner...";

                    Tuple<bool, string> copyResult = await Task.Run(() =>
                        MainThreadDispatcher.Invoke(() => CopyGstinDetailsToSapBp(oApplication, oCompany, formUid, lastResult)));

                    btnCopyToSap.Enabled = true;
                    btnCopyToSap.Text = "Copy to SAP BP";

                    if (copyResult.Item1)
                    {
                        banner.BackColor = Color.FromArgb(232, 245, 233);
                        lblBanner.ForeColor = Color.FromArgb(27, 94, 32);
                        lblBanner.Text = copyResult.Item2;
                        MessageBox.Show(copyResult.Item2, "Copied to SAP BP", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    }
                    else
                    {
                        banner.BackColor = Color.FromArgb(255, 235, 238);
                        lblBanner.ForeColor = Color.FromArgb(183, 28, 28);
                        lblBanner.Text = "Copy Failed: " + copyResult.Item2;
                        MessageBox.Show("Failed to copy details to SAP BP:\n\n" + copyResult.Item2, "Copy to SAP BP Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    }
                };

                dlg.ShowDialog();
            }
        }

        /// <summary>
        /// Copies all verified GSTIN details into the open SAP Business Partner via SAP DI API (runs on SAP main STA thread).
        /// Supports both Existing BP (Update) and Brand-New BP (Add).
        /// </summary>
        private static Tuple<bool, string> CopyGstinDetailsToSapBp(
            SAPbouiCOM.Application oApplication,
            SAPbobsCOM.Company oCompany,
            string formUid,
            GstinDetailsResult info)
        {
            SAPbobsCOM.BusinessPartners oBP = null;
            try
            {
                SAPbouiCOM.Form oForm = null;
                try { oForm = oApplication.Forms.Item(formUid); }
                catch
                {
                    return Tuple.Create(false, "The Business Partner Master Data window is no longer open.");
                }

                DBDataSource ocrd = oForm.DataSources.DBDataSources.Item("OCRD");
                string cardCode = (ocrd.GetValue("CardCode", 0) ?? "").Trim();
                string cardNameForm = (ocrd.GetValue("CardName", 0) ?? "").Trim();
                string cardTypeStr = (ocrd.GetValue("CardType", 0) ?? "C").Trim();
                string groupCodeStr = (ocrd.GetValue("GroupCode", 0) ?? "").Trim();
                string seriesStr = (ocrd.GetValue("Series", 0) ?? "").Trim();
                string currencyStr = (ocrd.GetValue("Currency", 0) ?? "").Trim();

                // Prepare mapped fields exactly as requested
                string tradeOrLegal = !string.IsNullOrWhiteSpace(info.TradeName) ? info.TradeName.Trim() : (info.LegalName ?? "").Trim();
                string addressId = Truncate(tradeOrLegal, 50);
                if (string.IsNullOrWhiteSpace(addressId)) addressId = "MAIN";

                string street = Truncate((info.AddrSt ?? "").Trim(), 100);
                string city = Truncate((info.AddrLoc ?? "").Trim(), 100);
                string doorBldgFloor = JoinNonEmpty(", ", info.AddrBno, info.AddrFlno, info.AddrBnm);

                // Ensure NEITHER Address Name 2 (addr1) NOR Address Name 3 (addr2) is ever empty
                string addr1 = "";
                string addr2 = "";
                string fallbackAddr = !string.IsNullOrWhiteSpace(street)
                    ? street
                    : (!string.IsNullOrWhiteSpace(city) ? city : addressId);

                if (!string.IsNullOrWhiteSpace(doorBldgFloor))
                {
                    if (doorBldgFloor.Length > 12)
                    {
                        addr1 = Truncate(doorBldgFloor.Substring(0, 12).Trim(), 50);
                        addr2 = Truncate(doorBldgFloor.Substring(12).Trim(), 50);
                    }
                    else
                    {
                        addr1 = Truncate(doorBldgFloor.Trim(), 50);
                        addr2 = Truncate(fallbackAddr, 50);
                    }
                }
                else
                {
                    string src = fallbackAddr;
                    if (src.Length > 12)
                    {
                        addr1 = Truncate(src.Substring(0, 12).Trim(), 50);
                        addr2 = Truncate(src.Substring(12).Trim(), 50);
                    }
                    else
                    {
                        addr1 = Truncate(src, 50);
                        addr2 = Truncate(!string.IsNullOrWhiteSpace(city) ? city : src, 50);
                    }
                }

                if (string.IsNullOrWhiteSpace(addr1)) addr1 = Truncate(fallbackAddr, 50);
                if (string.IsNullOrWhiteSpace(addr2) || addr2.Length < 3)
                    addr2 = Truncate(!string.IsNullOrWhiteSpace(street) ? street : (!string.IsNullOrWhiteSpace(city) ? city : addr1), 50);
                string zipCode = Truncate((info.Pincode ?? "").Trim(), 20);
                string country = !string.IsNullOrWhiteSpace(info.Gstin) ? "IN" : "";
                string sapState = (info.SapStateCode ?? "").Trim();
                string gstin = (info.Gstin ?? "").Trim().ToUpperInvariant();
                string pan = (info.Pan ?? "").Trim().ToUpperInvariant();
                int gstTypeCode = info.SapGstTypeCode > 0 ? info.SapGstTypeCode : 1;

                oBP = (SAPbobsCOM.BusinessPartners)oCompany.GetBusinessObject(SAPbobsCOM.BoObjectTypes.oBusinessPartners);

                bool existsInSap = !string.IsNullOrEmpty(cardCode) && oBP.GetByKey(cardCode);

                if (existsInSap)
                {
                    // --- EXISTING BP: Update via DI API ---
                    string activeAddrName = "";
                    try
                    {
                        DBDataSource crd1 = oForm.DataSources.DBDataSources.Item("CRD1");
                        if (crd1 != null && crd1.Size > 0 && crd1.Offset >= 0 && crd1.Offset < crd1.Size)
                            activeAddrName = (crd1.GetValue("Address", crd1.Offset) ?? "").Trim();
                    }
                    catch { }

                    ApplyAddressesToBp(oBP, addressId, activeAddrName, addr1, addr2, street, city, zipCode, country, sapState, gstin, gstTypeCode, allowRenameAddressId: true);
                    ApplyPanToBp(oBP, pan, addressId);

                    int ret = oBP.Update();
                    if (ret != 0)
                    {
                        // Retry without renaming AddressName in case SAP blocks renaming an Address ID already used in posted transactions
                        string firstErr = oCompany.GetLastErrorDescription();
                        Marshal.ReleaseComObject(oBP);
                        oBP = (SAPbobsCOM.BusinessPartners)oCompany.GetBusinessObject(SAPbobsCOM.BoObjectTypes.oBusinessPartners);
                        if (oBP.GetByKey(cardCode))
                        {
                            ApplyAddressesToBp(oBP, addressId, activeAddrName, addr1, addr2, street, city, zipCode, country, sapState, gstin, gstTypeCode, allowRenameAddressId: false);
                            ApplyPanToBp(oBP, pan, activeAddrName);
                            int ret2 = oBP.Update();
                            if (ret2 != 0)
                            {
                                return Tuple.Create(false, $"SAP DI API Error: {firstErr}");
                            }

                            RefreshBpForm(oApplication, oForm);
                            return Tuple.Create(true, $"Updated BP {cardCode} (GSTIN, PAN, State, GST Type & Address updated; kept existing Address ID '{activeAddrName}' because it is linked to transactions).");
                        }
                        return Tuple.Create(false, $"SAP DI API Error: {firstErr}");
                    }

                    RefreshBpForm(oApplication, oForm);
                    return Tuple.Create(true, $"Successfully updated SAP Business Partner {cardCode} with GSTIN, PAN, Trade Name Address ID, GST Type, State & Address!");
                }
                else
                {
                    // --- BRAND-NEW BP (Add Mode): Create via DI API and load onto Form 134 ---
                    if (int.TryParse(seriesStr, out int seriesInt) && seriesInt > 0)
                    {
                        oBP.Series = seriesInt;
                    }
                    if (!string.IsNullOrEmpty(cardCode))
                    {
                        oBP.CardCode = cardCode;
                    }

                    oBP.CardName = Truncate(!string.IsNullOrWhiteSpace(cardNameForm) ? cardNameForm : tradeOrLegal, 100);

                    if (cardTypeStr == "S") oBP.CardType = SAPbobsCOM.BoCardTypes.cSupplier;
                    else if (cardTypeStr == "L") oBP.CardType = SAPbobsCOM.BoCardTypes.cLid;
                    else oBP.CardType = SAPbobsCOM.BoCardTypes.cCustomer;

                    if (int.TryParse(groupCodeStr, out int grpInt) && grpInt > 0)
                    {
                        oBP.GroupCode = grpInt;
                    }
                    if (!string.IsNullOrEmpty(currencyStr))
                    {
                        oBP.Currency = currencyStr;
                    }

                    // Add both Bill-To / Pay-To and Ship-To / Ship-From addresses
                    AddAddressLine(oBP, SAPbobsCOM.BoAddressType.bo_BillTo, addressId, addr1, addr2, street, city, zipCode, country, sapState, gstin, gstTypeCode, isFirstLine: true);
                    AddAddressLine(oBP, SAPbobsCOM.BoAddressType.bo_ShipTo, addressId, addr1, addr2, street, city, zipCode, country, sapState, gstin, gstTypeCode, isFirstLine: false);
                    oBP.BilltoDefault = addressId;
                    oBP.ShipToDefault = addressId;

                    ApplyPanToBp(oBP, pan, addressId);

                    int addRet = oBP.Add();
                    if (addRet != 0)
                    {
                        return Tuple.Create(false, $"Could not create new BP in SAP: {oCompany.GetLastErrorDescription()}");
                    }

                    string newCode = oCompany.GetNewObjectKey();
                    try
                    {
                        oForm.Select();
                        oApplication.ActivateMenuItem("1281"); // Find mode
                        ((EditText)oForm.Items.Item("5").Specific).Value = newCode;
                        oForm.Items.Item("1").Click(BoCellClickType.ct_Regular);
                    }
                    catch { }

                    return Tuple.Create(true, $"Created new SAP Business Partner {newCode} with all verified GST details & PAN!");
                }
            }
            catch (Exception ex)
            {
                LoggerHelper.LogError("BpGstVerifyHandler.CopyGstinDetailsToSapBp", ex);
                return Tuple.Create(false, ex.Message);
            }
            finally
            {
                if (oBP != null)
                {
                    try { Marshal.ReleaseComObject(oBP); } catch { }
                }
            }
        }

        private static void ApplyAddressesToBp(
            SAPbobsCOM.BusinessPartners oBP,
            string targetAddressId,
            string activeAddrName,
            string addr1,
            string addr2,
            string street,
            string city,
            string zipCode,
            string country,
            string sapState,
            string gstin,
            int gstTypeCode,
            bool allowRenameAddressId)
        {
            bool updatedBillTo = false;
            bool updatedShipTo = false;

            for (int i = 0; i < oBP.Addresses.Count; i++)
            {
                oBP.Addresses.SetCurrentLine(i);
                string curName = (oBP.Addresses.AddressName ?? "").Trim();
                string curGst = (oBP.Addresses.GSTIN ?? "").Trim();
                if (string.IsNullOrEmpty(curName)) continue;

                bool matches = (!string.IsNullOrEmpty(activeAddrName) && string.Equals(curName, activeAddrName, StringComparison.OrdinalIgnoreCase))
                               || (!string.IsNullOrEmpty(curGst) && string.Equals(curGst, gstin, StringComparison.OrdinalIgnoreCase))
                               || oBP.Addresses.Count <= 2;

                if (!matches) continue;

                if (oBP.Addresses.AddressType == SAPbobsCOM.BoAddressType.bo_BillTo && !updatedBillTo)
                {
                    SetAddressFields(oBP.Addresses, targetAddressId, addr1, addr2, street, city, zipCode, country, sapState, gstin, gstTypeCode, allowRenameAddressId);
                    if (allowRenameAddressId && string.Equals(oBP.BilltoDefault ?? "", curName, StringComparison.OrdinalIgnoreCase))
                        oBP.BilltoDefault = targetAddressId;
                    updatedBillTo = true;
                }
                else if (oBP.Addresses.AddressType == SAPbobsCOM.BoAddressType.bo_ShipTo && !updatedShipTo)
                {
                    SetAddressFields(oBP.Addresses, targetAddressId, addr1, addr2, street, city, zipCode, country, sapState, gstin, gstTypeCode, allowRenameAddressId);
                    if (allowRenameAddressId && string.Equals(oBP.ShipToDefault ?? "", curName, StringComparison.OrdinalIgnoreCase))
                        oBP.ShipToDefault = targetAddressId;
                    updatedShipTo = true;
                }
            }

            bool hasAnyValidLine = false;
            for (int i = 0; i < oBP.Addresses.Count; i++)
            {
                oBP.Addresses.SetCurrentLine(i);
                if (!string.IsNullOrEmpty((oBP.Addresses.AddressName ?? "").Trim()))
                {
                    hasAnyValidLine = true;
                    break;
                }
            }

            if (!updatedBillTo)
            {
                AddAddressLine(oBP, SAPbobsCOM.BoAddressType.bo_BillTo, targetAddressId, addr1, addr2, street, city, zipCode, country, sapState, gstin, gstTypeCode, isFirstLine: !hasAnyValidLine);
                hasAnyValidLine = true;
                if (string.IsNullOrEmpty(oBP.BilltoDefault)) oBP.BilltoDefault = targetAddressId;
            }
            if (!updatedShipTo)
            {
                AddAddressLine(oBP, SAPbobsCOM.BoAddressType.bo_ShipTo, targetAddressId, addr1, addr2, street, city, zipCode, country, sapState, gstin, gstTypeCode, isFirstLine: !hasAnyValidLine);
                if (string.IsNullOrEmpty(oBP.ShipToDefault)) oBP.ShipToDefault = targetAddressId;
            }
        }

        private static void AddAddressLine(
            SAPbobsCOM.BusinessPartners oBP,
            SAPbobsCOM.BoAddressType addrType,
            string addressId,
            string addr1,
            string addr2,
            string street,
            string city,
            string zipCode,
            string country,
            string sapState,
            string gstin,
            int gstTypeCode,
            bool isFirstLine)
        {
            if (!isFirstLine)
            {
                oBP.Addresses.Add();
            }
            oBP.Addresses.SetCurrentLine(oBP.Addresses.Count - 1);
            oBP.Addresses.AddressType = addrType;
            SetAddressFields(oBP.Addresses, addressId, addr1, addr2, street, city, zipCode, country, sapState, gstin, gstTypeCode, allowRenameAddressId: true);
        }

        private static void SetAddressFields(
            SAPbobsCOM.BPAddresses oAddr,
            string addressId,
            string addr1,
            string addr2,
            string street,
            string city,
            string zipCode,
            string country,
            string sapState,
            string gstin,
            int gstTypeCode,
            bool allowRenameAddressId)
        {
            if (allowRenameAddressId && !string.IsNullOrWhiteSpace(addressId))
                oAddr.AddressName = addressId;

            oAddr.AddressName2 = addr1;
            oAddr.AddressName3 = addr2;
            oAddr.Street = street;
            oAddr.City = city;
            oAddr.ZipCode = zipCode;

            // Set Country BEFORE State so SAP validates the State against India ("IN")
            if (!string.IsNullOrEmpty(country))
                oAddr.Country = country;

            if (!string.IsNullOrEmpty(sapState))
                oAddr.State = sapState;

            if (!string.IsNullOrEmpty(gstin))
            {
                oAddr.GSTIN = gstin;
                oAddr.GstType = (SAPbobsCOM.BoGSTRegnTypeEnum)gstTypeCode;
            }
        }

        private static void ApplyPanToBp(SAPbobsCOM.BusinessPartners oBP, string pan, string addressId)
        {
            if (string.IsNullOrWhiteSpace(pan)) return;

            bool updatedHeader = false;
            for (int i = 0; i < oBP.FiscalTaxID.Count; i++)
            {
                oBP.FiscalTaxID.SetCurrentLine(i);
                string addr = (oBP.FiscalTaxID.Address ?? "").Trim();
                if (string.IsNullOrEmpty(addr))
                {
                    oBP.FiscalTaxID.TaxId0 = pan;
                    updatedHeader = true;
                }
                else if (!string.IsNullOrEmpty(addressId) && string.Equals(addr, addressId, StringComparison.OrdinalIgnoreCase))
                {
                    oBP.FiscalTaxID.TaxId0 = pan;
                }
            }

            if (!updatedHeader)
            {
                if (oBP.FiscalTaxID.Count > 0)
                {
                    oBP.FiscalTaxID.SetCurrentLine(oBP.FiscalTaxID.Count - 1);
                    if (!string.IsNullOrEmpty((oBP.FiscalTaxID.Address ?? "").Trim()) ||
                        !string.IsNullOrEmpty((oBP.FiscalTaxID.TaxId0 ?? "").Trim()))
                    {
                        oBP.FiscalTaxID.Add();
                    }
                }
                oBP.FiscalTaxID.SetCurrentLine(oBP.FiscalTaxID.Count - 1);
                oBP.FiscalTaxID.Address = "";
                oBP.FiscalTaxID.TaxId0 = pan;
            }
        }

        private static void RefreshBpForm(SAPbouiCOM.Application oApplication, SAPbouiCOM.Form oForm)
        {
            try
            {
                oForm.Select();
                oApplication.ActivateMenuItem("1304"); // Refresh Record
            }
            catch { }
        }

        private static string Truncate(string s, int maxLen)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Length <= maxLen ? s : s.Substring(0, maxLen).Trim();
        }

        private static string ValOrDash(string s) => string.IsNullOrWhiteSpace(s) ? "-" : s;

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
            sb.AppendLine($"Taxpayer Type: {info.TaxpayerTypeDesc} (SAP: {info.SapGstTypeName})");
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

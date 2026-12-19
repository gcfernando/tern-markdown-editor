using System;
using System.IO;
using System.Threading;
using System.Windows.Threading;
using Microsoft.Deployment.WindowsInstaller;

namespace TernSetup
{
    public sealed class Embedded : IEmbeddedUI
    {
        readonly ManualResetEvent ready = new ManualResetEvent(false);
        Thread ui;
        Wizard wizard;
        string product;
        bool committed, failed;
        double total, ticks;
        Exception startupError;

        public bool Initialize(Session session, string resourcePath, ref InstallUIOptions level)
        {
            var requested = level & (InstallUIOptions)7;
            bool installed = !String.IsNullOrEmpty(session["Installed"]);
            bool remove = installed && session["REMOVE"] == "ALL";
            session.Log("Tern wizard level=" + requested + " installed=" + installed + " remove=" + remove + " action=" + session["ACTION"]);
            if ((requested != InstallUIOptions.Full && !(requested == InstallUIOptions.Basic && remove))
                || session["UPGRADINGPRODUCTCODE"] != "" || session["PATCH"] != "" || (session["ACTION"] != "" && session["ACTION"] != "INSTALL"))
                return false;

            product = session["ProductCode"];
            string folder = session["INSTALLFOLDER"];
            if (String.IsNullOrEmpty(folder))
                folder = Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Tern\Installer", "InstallLocation", null) as string;
            if (String.IsNullOrEmpty(folder))
                folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Tern");
            bool repair = installed && session["REINSTALL"] != "";
            ui = new Thread(delegate()
            {
                try
                {
                    wizard = new Wizard(folder, () => ready.Set());
                    if (remove) wizard.Remove();
                    else if (repair) wizard.Repair();
                    else if (installed) wizard.Manage();
                    else wizard.License();
                    wizard.Window.ShowDialog();
                }
                catch (Exception ex) { startupError = ex; }
                finally
                {
                    Dispatcher.CurrentDispatcher.InvokeShutdown();
                    ready.Set();
                }
            });
            ui.SetApartmentState(ApartmentState.STA);
            ui.Start();
            ready.WaitOne();
            if (startupError != null)
            {
                session.Log("Tern wizard initialization failed: " + startupError);
                throw new InstallerException("Could not initialize Tern Setup.");
            }
            if (!wizard.Accepted) throw new InstallCanceledException();
            if (wizard.Mode == Operation.Remove) session["REMOVE"] = "ALL";
            else if (wizard.Mode == Operation.Repair)
            {
                session["REINSTALL"] = "ALL";
                session["REINSTALLMODE"] = "omus";
            }
            else
            {
                session["TERNCHOSENFOLDER"] = wizard.Folder;
                session["STARTMENUSHORTCUT"] = wizard.StartMenu ? "1" : "0";
                session["DESKTOPSHORTCUT"] = wizard.Desktop ? "1" : "0";
            }
            level = InstallUIOptions.Silent | InstallUIOptions.SourceResolutionOnly;
            return true;
        }

        public MessageResult ProcessMessage(InstallMessage type, Record record, MessageButtons buttons,
            MessageIcon icon, MessageDefaultButton defaultButton)
        {
            if (type == InstallMessage.FatalExit) failed = true;
            if (type == InstallMessage.ActionStart)
            {
                var action = record.GetString(1);
                if (action == "TernSetupCommitted") committed = true;
                // MSI descriptions can contain unexpanded fields such as File: [1], Directory: [9].
                // Only use the action identifier to choose user-facing text.
                Report(ProgressText(action, wizard.Mode));
            }
            if (type == InstallMessage.Progress && record.FieldCount >= 2)
            {
                if (wizard.CancelRequested && !committed) return MessageResult.Cancel;
                switch (record.GetInteger(1))
                {
                    case 0: total = record.GetInteger(2); ticks = 0; break;
                    case 2: ticks += record.GetInteger(2); break;
                    case 3: total += record.GetInteger(2); break;
                }
                Report(null);
            }
            if (type == InstallMessage.Error || type == InstallMessage.OutOfDiskSpace ||
                type == InstallMessage.FilesInUse || type == InstallMessage.RMFilesInUse || type == InstallMessage.User)
            {
                bool locked = type == InstallMessage.FilesInUse || type == InstallMessage.RMFilesInUse;
                string message = locked ? "Save your work and close Tern, then retry." : record.ToString();
                var result = System.Windows.Forms.MessageBox.Show(message, "Tern Setup",
                    locked ? System.Windows.Forms.MessageBoxButtons.RetryCancel : (System.Windows.Forms.MessageBoxButtons)buttons);
                return (MessageResult)result;
            }
            return MessageResult.None;
        }

        internal static string ProgressText(string action, Operation mode)
        {
            switch (action)
            {
                case "FindRelatedProducts":
                case "AppSearch":
                    return "Checking for an existing Tern installation…";
                case "CostInitialize":
                case "FileCost":
                case "CostFinalize":
                    return "Checking available disk space…";
                case "InstallValidate":
                case "InstallInitialize":
                case "ProcessComponents":
                    return "Checking which files need to change…";
                case "RemoveExistingProducts":
                    return "Removing the previous version of Tern…";
                case "CreateFolders":
                    return "Preparing folders for Tern…";
                case "InstallFiles":
                    return mode == Operation.Repair ? "Restoring Tern’s application files…" : "Copying Tern’s application files…";
                case "RemoveFiles":
                    return "Removing Tern’s application files…";
                case "RemoveFolders":
                    return "Removing empty Tern folders…";
                case "CreateShortcuts":
                    return "Setting up Tern shortcuts…";
                case "RemoveShortcuts":
                    return "Removing Tern shortcuts…";
                case "WriteRegistryValues":
                case "RemoveRegistryValues":
                case "RegisterProduct":
                case "PublishProduct":
                case "PublishFeatures":
                case "UnpublishFeatures":
                    return "Updating Windows settings for Tern…";
                case "InstallFinalize":
                case "TernSetupCommitted":
                    return "Finishing up…";
                default:
                    if (mode == Operation.Remove) return "Uninstalling Tern…";
                    if (mode == Operation.Repair) return "Repairing Tern…";
                    return "Installing Tern…";
            }
        }

        void Report(string action)
        {
            double value = total > 0 ? Math.Min(100, 100 * ticks / total) : -1;
            wizard.Window.Dispatcher.BeginInvoke(new Action(() => wizard.Update(action, value)));
        }

        public void Shutdown()
        {
            // Require a post-InstallFinalize signal AND the expected registered product state.
            bool ok = committed && !failed && startupError == null;
            if (ok)
            {
                try { ok = new ProductInstallation(product).IsInstalled == (wizard.Mode != Operation.Remove); }
                catch (InstallerException) { ok = false; }
            }
            wizard.Window.Dispatcher.BeginInvoke(new Action(() => wizard.Finish(ok)));
            ui.Join();
            ready.Dispose();
        }
    }
}

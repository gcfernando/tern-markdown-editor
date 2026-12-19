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
                var text = record.FieldCount >= 2 ? record.GetString(2) : "";
                if (!String.IsNullOrWhiteSpace(text)) Report(text);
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

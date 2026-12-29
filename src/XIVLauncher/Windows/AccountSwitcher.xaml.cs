using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.ComTypes;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CheapLoc;
using XIVLauncher.Accounts;
using XIVLauncher.Common;
using XIVLauncher.Common.Windows;
using XIVLauncher.Windows.ViewModel;

namespace XIVLauncher.Windows
{
    /// <summary>
    /// Interaction logic for AccountSwitcher.xaml
    /// </summary>
    public partial class AccountSwitcher : Window
    {
        private readonly AccountManager _accountManager;

        private System.Windows.Point startPoint;
        private ListViewItem draggedItem;

        public EventHandler<XivAccount> OnAccountSwitchedEventHandler;
        public EventHandler<XivAccount> OnSavePasswordChangedEventHandler;

        public AccountSwitcher(AccountManager accountManager)
        {
            InitializeComponent();

            DataContext = new AccountSwitcherViewModel();

            _accountManager = accountManager;

            RefreshEntries();
        }

        private void RefreshEntries()
        {
            var accountEntries = new List<AccountSwitcherEntry>();

            foreach (var accountManagerAccount in _accountManager.Accounts)
            {
                var entry = new AccountSwitcherEntry
                {
                    Account = accountManagerAccount
                };

                Task.Run(async () =>
                {
                    if (string.IsNullOrEmpty(accountManagerAccount.ThumbnailUrl))
                        accountManagerAccount.ThumbnailUrl = accountManagerAccount.FindCharacterThumb();

                    await entry.UpdateProfileImage();
                });

                accountEntries.Add(entry);
            }

            _accountManager.Save();

            AccountListView.ItemsSource = accountEntries;
        }

        private bool _closing = false;
        private bool _isShowingDialog;
        private bool _isSyncingSavePasswordCheck;

        private void AccountListView_OnMouseUp(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Left)
                return;

            if (!(AccountListView.SelectedItem is AccountSwitcherEntry selectedEntry))
                return;

            OnAccountSwitchedEventHandler?.Invoke(this, selectedEntry.Account);

            _closing = true;
            Close();
        }

        private void AccountListViewContext_Opened(object sender, RoutedEventArgs e)
        {
            if (!(AccountListView.SelectedItem is AccountSwitcherEntry selectedEntry))
            {
                return;
            }

            _isSyncingSavePasswordCheck = true;
            AccountEntrySavePasswordCheck.IsChecked = !selectedEntry.Account.SavePassword;
            _isSyncingSavePasswordCheck = false;
        }

        private void AccountSwitcher_OnDeactivated(object sender, EventArgs e)
        {
            if (!_closing && !_isShowingDialog)
                Close();
        }

        private Bitmap BitmapImage2Bitmap(BitmapImage bitmapImage)
        {
            using(MemoryStream outStream = new MemoryStream())
            {
                BitmapEncoder enc = new BmpBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(bitmapImage));
                enc.Save(outStream);
                System.Drawing.Bitmap bitmap = new System.Drawing.Bitmap(outStream);

                return new Bitmap(bitmap);
            }
        }

        // https://stackoverflow.com/questions/11434673/bitmap-save-to-save-an-icon-actually-saves-a-png
        void SaveAsIcon(Bitmap sourceBitmap, string filePath)
        {
            FileStream fs = new FileStream(filePath, FileMode.Create);
            // ICO header
            fs.WriteByte(0); fs.WriteByte(0);
            fs.WriteByte(1); fs.WriteByte(0);
            fs.WriteByte(1); fs.WriteByte(0);

            // Image size
            fs.WriteByte((byte)sourceBitmap.Width);
            fs.WriteByte((byte)sourceBitmap.Height);
            // Palette
            fs.WriteByte(0);
            // Reserved
            fs.WriteByte(0);
            // Number of color planes
            fs.WriteByte(0); fs.WriteByte(0);
            // Bits per pixel
            fs.WriteByte(32); fs.WriteByte(0);

            // Data size, will be written after the data
            fs.WriteByte(0);
            fs.WriteByte(0);
            fs.WriteByte(0);
            fs.WriteByte(0);

            // Offset to image data, fixed at 22
            fs.WriteByte(22);
            fs.WriteByte(0);
            fs.WriteByte(0);
            fs.WriteByte(0);

            // Writing actual data
            sourceBitmap.Save(fs, ImageFormat.Png);

            // Getting data length (file length minus header)
            long len = fs.Length - 22;

            // Write it in the correct place
            fs.Seek(14, SeekOrigin.Begin);
            fs.WriteByte((byte)len);
            fs.WriteByte((byte)(len >> 8));

            fs.Close();
        }

        private void CreateDesktopShortcut_OnClick(object sender, RoutedEventArgs e)
        {
            if (!(AccountListView.SelectedItem is AccountSwitcherEntry selectedEntry))
                return;

            var thumbnailPath = System.Reflection.Assembly.GetEntryAssembly().Location;

            if (!string.IsNullOrEmpty(selectedEntry.Account.ThumbnailUrl))
            {
                var thumbnailDirectory = Path.Combine(Paths.RoamingPath, "profileIcons");
                Directory.CreateDirectory(thumbnailDirectory);

                thumbnailPath = Path.Combine(thumbnailDirectory, $"{selectedEntry.Account.Id}.ico");

                SaveAsIcon(BitmapImage2Bitmap((BitmapImage)selectedEntry.ProfileImage), thumbnailPath);
            }

            var link = (IShellLink)new ShellLink();
            link.SetDescription($"Open XIVLauncher with the \"{selectedEntry.Account.UserName}\" account.");
            link.SetPath(Path.Combine(new DirectoryInfo(Environment.CurrentDirectory).Parent!.FullName, "XIVLauncher.exe"));
            link.SetArguments($"--account={selectedEntry.Account.Id}");
            link.SetWorkingDirectory(Environment.CurrentDirectory);
            link.SetIconLocation(thumbnailPath, 0);

            var file = (IPersistFile)link;
            var desktopPath = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            var fileName = $"XIVLauncher - {selectedEntry.Account.UserName}{(selectedEntry.Account.UseSteamServiceAccount ? " (Steam)" : "")}.lnk";
            fileName = string.Join("_", fileName.Split(Path.GetInvalidFileNameChars(), StringSplitOptions.RemoveEmptyEntries));
            file.Save(Path.Combine(desktopPath, fileName), false);
        }

        private void RemoveAccount_OnClick(object sender, RoutedEventArgs e)
        {
            if (!(AccountListView.SelectedItem is AccountSwitcherEntry selectedEntry))
                return;

            var sharesPassword = _accountManager.SharesSavedPassword(selectedEntry.Account);

            _accountManager.RemoveAccount(selectedEntry.Account);

            RefreshEntries();

            if (sharesPassword)
            {
                ShowInfo(string.Format(Loc.Localize("AccountSwitcherSharedPasswordKept",
                        "Passwords are saved per username, so the saved password was kept for your other accounts with the username \"{0}\"."),
                    selectedEntry.Account.UserName));
            }
        }

        private void SetProfilePicture_OnClick(object sender, RoutedEventArgs e)
        {
            if (!(AccountListView.SelectedItem is AccountSwitcherEntry selectedEntry))
                return;

            var inputDialog = new ProfilePictureInputWindow(selectedEntry.Account);
            inputDialog.ShowDialog();

            var account = _accountManager.Accounts.First(a => a.Id == selectedEntry.Account.Id);
            account.ChosenCharacterName = inputDialog.ResultName;
            account.ChosenCharacterWorld = inputDialog.ResultWorld;
            _accountManager.Save();

            RefreshEntries();
        }

        private void DontSavePassword_OnChecked(object sender, RoutedEventArgs e)
        {
            if (_isSyncingSavePasswordCheck)
            {
                return;
            }

            if (!(AccountListView.SelectedItem is AccountSwitcherEntry selectedEntry))
                return;

            var account = _accountManager.Accounts.First(a => a.Id == selectedEntry.Account.Id);
            var sharesPassword = _accountManager.SharesSavedPassword(account);

            _accountManager.ForgetPassword(account);
            OnSavePasswordChangedEventHandler?.Invoke(this, account);

            if (!sharesPassword)
            {
                return;
            }

            ShowInfo(string.Format(Loc.Localize("AccountSwitcherSharedPasswordRemoved",
                    "Passwords are saved per username, so the saved password of your other accounts with the username \"{0}\" has been removed as well."),
                account.UserName));
        }

        private void ShowInfo(string text)
        {
            _isShowingDialog = true;

            CustomMessageBox.Builder
                .NewFrom(text)
                .WithImage(MessageBoxImage.Information)
                .WithButtons(MessageBoxButton.OK)
                .WithParentWindow(this)
                .Show();

            _isShowingDialog = false;
        }

        private void DontSavePassword_OnUnchecked(object sender, RoutedEventArgs e)
        {
            if (_isSyncingSavePasswordCheck)
            {
                return;
            }

            if (!(AccountListView.SelectedItem is AccountSwitcherEntry selectedEntry))
                return;

            var account = _accountManager.Accounts.First(a => a.Id == selectedEntry.Account.Id);
            account.SavePassword = true;
            _accountManager.Save();
            OnSavePasswordChangedEventHandler?.Invoke(this, account);
        }

        private void AccountListView_OnPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            this.startPoint = e.GetPosition(null);
            this.draggedItem = FindAncestor<ListViewItem>((DependencyObject)e.OriginalSource);

            if (this.draggedItem == null)
                return;

            this.draggedItem.IsSelected = true;
        }

        private void AccountListView_OnPreviewMouseMove(object sender, MouseEventArgs e)
        {
            var mousePos = e.GetPosition(null);
            var diff = this.startPoint - mousePos;

            if (sender is ListView listView &&
                FindAncestor<ListViewItem>((DependencyObject)e.OriginalSource) is ListViewItem listViewItem &&
                listView.ItemContainerGenerator.ItemFromContainer(listViewItem) is AccountSwitcherEntry accountEntry &&
                e.LeftButton == MouseButtonState.Pressed &&
                (this.draggedItem != null && (Math.Abs(diff.X) > SystemParameters.MinimumHorizontalDragDistance || Math.Abs(diff.Y) > SystemParameters.MinimumVerticalDragDistance)))
            {
                var data = new DataObject("AccountSwitcherEntry", accountEntry);
                DragDrop.DoDragDrop(listViewItem, data, DragDropEffects.Move);
            }
        }

        private void AccountListView_OnDrop(object sender, DragEventArgs e)
        {
            if (this.draggedItem == null)
                return;

            var targetItem = FindAncestor<ListViewItem>((DependencyObject)e.OriginalSource);

            if (targetItem == null)
                return;

            var targetIndex = AccountListView.ItemContainerGenerator.IndexFromContainer(targetItem);
            var draggedIndex = AccountListView.ItemContainerGenerator.IndexFromContainer(this.draggedItem);

            if (targetIndex < 0 || draggedIndex < 0)
                return;

            var accountEntries = AccountListView.ItemsSource as List<AccountSwitcherEntry>;

            if (accountEntries == null)
                return;

            var draggedEntry = accountEntries[draggedIndex];
            accountEntries.RemoveAt(draggedIndex);
            accountEntries.Insert(targetIndex, draggedEntry);

            _accountManager.Accounts.Clear();
            foreach (var accountEntry in accountEntries)
                _accountManager.Accounts.Add(accountEntry.Account);

            _accountManager.Save();
            RefreshEntries();
        }

        private static T FindAncestor<T>(DependencyObject current) where T : DependencyObject
        {
            do
            {
                if (current is T ancestor)
                    return ancestor;

                current = VisualTreeHelper.GetParent(current);
            }
            while (current != null);

            return null;
        }
    }
}

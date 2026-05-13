using Microsoft.Extensions.Configuration;     // Reads appsettings.json
using Serilog;                                // Writes proper log files
using System;                                 // For DateTime, Exception
using System.Collections.Concurrent;          // For thread-safe queue/dictionary
using System.Collections.Generic;             // For List
using System.IO;                              // For file/folder operations
using System.Linq;                            // For ToList()
using System.Threading.Tasks;                 // For async background work
using System.Timers;                          // For ElapsedEventArgs
using System.Windows;                         // For WPF Window and RoutedEventArgs
using Forms = System.Windows.Forms;           // For FolderBrowserDialog without name conflict

namespace FileCopy
{
    public partial class MainWindow : Window
    {
        private System.Timers.Timer _timer;                    // Timer that processes queued files every few minutes
        private FileSystemWatcher _watcher;                    // Watches the source folder for new/changed files

        private readonly ConcurrentQueue<string> _pendingFiles = new(); // Stores files waiting to be copied
        private readonly ConcurrentDictionary<string, byte> _pendingFileSet = new(StringComparer.OrdinalIgnoreCase); // Prevents duplicate queue entries

        private bool _isCopying = false;                       // Stops two copy processes from running at same time
        private DateTime _lastCopyTime = DateTime.Now;         // Used for custom date copy logic

        private IConfiguration _configuration;                 // Stores appsettings.json config
        private string _sourceFolder;                          // Source folder from config
        private string _destinationFolder;                     // Destination folder from config
        private int _intervalMinutes;                          // Timer interval from config

        public MainWindow()
        {
            InitializeComponent();                             // Loads the UI from MainWindow.xaml

            LoadAppSettings();                                 // Loads config and Serilog first

            btnStart.Click += BtnStart_Click;                  // Start automatic watching/copying
            btnStop.Click += BtnStop_Click;                    // Stop automatic watching/copying
            btnCopyNow.Click += BtnCopyNow_Click;              // Copy queued files now, or files from selected date
            btnClearLogs.Click += BtnClearLogs_Click;          // Clear UI logs
            btnCopyAllNow.Click += BtnCopyAllNow_Click;        // Copy all files manually

            chkUseCustomDate.Checked += ChkUseCustomDate_Changed;     // Show custom date picker
            chkUseCustomDate.Unchecked += ChkUseCustomDate_Changed;   // Hide custom date picker

            dpLastCopy.Visibility = Visibility.Collapsed;      // Hide date picker by default
            lblLastCopy.Visibility = Visibility.Visible;       // Show normal last copy text by default

            AddLog("Application started.");
        }

        private void BtnStart_Click(object sender, RoutedEventArgs e)
        {
            if (_timer != null)                                // Prevent starting twice
            {
                AddLog("Copy service is already running.");
                return;
            }

            string sourceFolder = txtSourceFolder.Text.Trim();             // Get source folder from UI
            string destinationFolder = txtDestinationFolder.Text.Trim();   // Get destination folder from UI

            if (!Directory.Exists(sourceFolder))               // Validate source folder
            {
                AddLog($"Source folder not found: {sourceFolder}");
                return;
            }

            if (string.IsNullOrWhiteSpace(destinationFolder))   // Validate destination folder
            {
                AddLog("Destination folder cannot be empty.");
                return;
            }

            if (!int.TryParse(txtInterval.Text, out int intervalMinutes) || intervalMinutes <= 0)
            {
                AddLog("Invalid interval. Please enter a valid number of minutes.");
                return;
            }

            Directory.CreateDirectory(destinationFolder);       // Create destination folder if it does not exist

            ClearPendingQueue();                               // Clear old queue before starting fresh
            StartWatcher(sourceFolder);                        // Start watching the source folder

            _timer = new System.Timers.Timer(intervalMinutes * 60 * 1000); // Convert minutes to milliseconds
            _timer.Elapsed += Timer_Elapsed;                   // Timer will process queued files
            _timer.AutoReset = false;                          // Prevent timer overlap
            _timer.Start();                                    // Start timer

            lblStatus.Text = "Running";                        // Update UI status
            lblStatus.Foreground = System.Windows.Media.Brushes.Green;

            AddLog($"Started watching: {sourceFolder}");
            AddLog($"Files will be copied every {intervalMinutes} minute(s).");
        }

        private void BtnStop_Click(object sender, RoutedEventArgs e)
        {
            StopTimer();                                       // Stop timer
            StopWatcher();                                     // Stop folder watcher

            lblStatus.Text = "Stopped";                        // Update UI status
            lblStatus.Foreground = System.Windows.Media.Brushes.Red;

            AddLog("Stopped copying service.");
        }

        private async void BtnCopyNow_Click(object sender, RoutedEventArgs e)
        {
            if (chkUseCustomDate.IsChecked == true)             // If user wants to copy from a specific date
            {
                if (dpLastCopy.SelectedDate == null)            // Make sure date is selected
                {
                    AddLog("Please select a custom date first.");
                    return;
                }

                DateTime selectedDate = dpLastCopy.SelectedDate.Value.Date; // Date only, starts at 12:00 AM
                _lastCopyTime = selectedDate;

                AddLog($"Custom date selected: {selectedDate:dd-MMM-yyyy}");
                await QueueFilesFromDateAsync(selectedDate);    // Scan once and queue files from selected date
            }

            await ProcessQueuedFilesAsync();                    // Copy queued files immediately
        }

        private async void BtnCopyAllNow_Click(object sender, RoutedEventArgs e)
        {
            await CopyAllFilesNowAsync();                       // Manual full-folder copy
        }

        private void BtnClearLogs_Click(object sender, RoutedEventArgs e)
        {
            txtLogs.Clear();                                    // Clear only UI logs
            AddLog("Logs cleared.");
        }

        private async void Timer_Elapsed(object sender, ElapsedEventArgs e)
        {
            await ProcessQueuedFilesAsync();                    // Copy only files in queue

            if (_timer != null)                                 // Restart timer if service is still running
            {
                _timer.Start();
            }
        }

        private void StartWatcher(string sourceFolder)
        {
            StopWatcher();                                      // Dispose old watcher if any

            _watcher = new FileSystemWatcher(sourceFolder);     // Watch the source folder
            _watcher.IncludeSubdirectories = chkSubfolders.IsChecked == true; // Include subfolders if checked
            _watcher.Filter = "*.*";                            // Watch all file types

            _watcher.NotifyFilter =
                NotifyFilters.FileName |
                NotifyFilters.CreationTime |
                NotifyFilters.LastWrite |
                NotifyFilters.Size;                             // Watch common file changes

            _watcher.Created += Watcher_FileDetected;           // File created/copied into folder
            _watcher.Changed += Watcher_FileDetected;           // File changed after creation
            _watcher.Renamed += Watcher_FileRenamed;            // File renamed into folder
            _watcher.Error += Watcher_Error;                    // Watcher error handler

            _watcher.EnableRaisingEvents = true;                // Start watching
        }

        private void StopWatcher()
        {
            if (_watcher == null)
                return;

            _watcher.EnableRaisingEvents = false;               // Stop watcher events
            _watcher.Created -= Watcher_FileDetected;
            _watcher.Changed -= Watcher_FileDetected;
            _watcher.Renamed -= Watcher_FileRenamed;
            _watcher.Error -= Watcher_Error;
            _watcher.Dispose();                                 // Release watcher
            _watcher = null;
        }

        private void StopTimer()
        {
            _timer?.Stop();                                     // Stop timer if it exists
            _timer?.Dispose();                                  // Release timer resources
            _timer = null;                                      // Clear timer variable
        }

        private void Watcher_FileDetected(object sender, FileSystemEventArgs e)
        {
            QueueFile(e.FullPath);                              // Add detected file to queue
        }

        private void Watcher_FileRenamed(object sender, RenamedEventArgs e)
        {
            QueueFile(e.FullPath);                              // Add renamed file to queue
        }

        private void Watcher_Error(object sender, ErrorEventArgs e)
        {
            AddLog($"Watcher error: {e.GetException().Message}");
            Log.Error(e.GetException(), "FileSystemWatcher error");
        }

        private void QueueFile(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath))             // Ignore empty paths
                return;

            if (Directory.Exists(filePath))                      // Ignore folders
                return;

            if (_pendingFileSet.TryAdd(filePath, 0))             // Prevent duplicate entries
            {
                _pendingFiles.Enqueue(filePath);                 // Add file to queue
                Log.Information("Queued file: {FilePath}", filePath);
            }
        }

        private async Task ProcessQueuedFilesAsync()
        {
            if (_isCopying)                                      // Prevent overlapping copy runs
            {
                AddLog("Previous copy process is still running. Skipping this round.");
                return;
            }

            _isCopying = true;

            int copied = 0;                                      // Count copied files
            int skipped = 0;                                     // Count skipped files
            int errors = 0;                                      // Count errors

            try
            {
                string sourceFolder = GetSourceFolderFromUi();               // Get latest source folder
                string destinationFolder = GetDestinationFolderFromUi();     // Get latest destination folder
                bool includeSubfolders = GetIncludeSubfoldersFromUi();       // Get subfolder option

                if (!Directory.Exists(sourceFolder))              // Validate source
                {
                    AddLog($"Source folder not found: {sourceFolder}");
                    return;
                }

                Directory.CreateDirectory(destinationFolder);      // Ensure destination exists

                while (_pendingFiles.TryDequeue(out string sourceFile)) // Process only queued files
                {
                    _pendingFileSet.TryRemove(sourceFile, out _);  // Remove from duplicate tracking

                    if (!File.Exists(sourceFile))                  // File may have been moved/deleted
                    {
                        skipped++;
                        Log.Warning("Skipped missing file: {SourceFile}", sourceFile);
                        continue;
                    }

                    try
                    {
                        bool fileReady = await WaitForFileReadyAsync(sourceFile); // Wait if file is still being copied

                        if (!fileReady)
                        {
                            errors++;
                            Log.Warning("File was not ready after waiting: {SourceFile}", sourceFile);
                            continue;
                        }

                        string destinationFile = BuildDestinationPath(sourceFolder, destinationFolder, sourceFile, includeSubfolders);

                        Directory.CreateDirectory(Path.GetDirectoryName(destinationFile)); // Create subfolder path if needed

                        File.Copy(sourceFile, destinationFile, true); // Copy and overwrite if same file exists

                        copied++; // Increase copied count

                        string copiedFileName = Path.GetFileName(sourceFile); // Get only file name

                        AddLog($"Copied file: {copiedFileName}"); // Show copied file name in the UI log

                        Log.Information("Copied file from {SourceFile} to {DestinationFile}", sourceFile, destinationFile); // Write full details to log file
                    }
                    catch (Exception ex)
                    {
                        errors++;
                        Log.Error(ex, "Error copying queued file: {SourceFile}", sourceFile);
                    }
                }

                UpdateStatusLabels(copied, skipped, errors);       // Update UI counts

                if (copied == 0 && skipped == 0 && errors == 0)
                    AddLog("No queued files to copy.");
                else
                    AddLog($"Queued copy completed. Copied: {copied}, Skipped: {skipped}, Errors: {errors}");
            }
            catch (Exception ex)
            {
                AddLog($"General queue copy error: {ex.Message}");
                Log.Error(ex, "General queue copy error");
            }
            finally
            {
                _isCopying = false;                                // Allow next run
            }
        }

        private async Task CopyAllFilesNowAsync()
        {
            if (_isCopying)                                         // Prevent overlapping
            {
                AddLog("Another copy process is already running.");
                return;
            }

            _isCopying = true;

            int copied = 0;
            int errors = 0;

            try
            {
                string sourceFolder = GetSourceFolderFromUi();
                string destinationFolder = GetDestinationFolderFromUi();
                bool includeSubfolders = GetIncludeSubfoldersFromUi();

                if (!Directory.Exists(sourceFolder))
                {
                    AddLog($"Source folder not found: {sourceFolder}");
                    return;
                }

                Directory.CreateDirectory(destinationFolder);

                SearchOption searchOption = includeSubfolders ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;

                List<string> files = await Task.Run(() =>
                    Directory.EnumerateFiles(sourceFolder, "*.*", searchOption).ToList()
                );                                                 // Scan all files only because user clicked Copy All Now

                AddLog($"Copy All Now started. Files found: {files.Count}");

                foreach (string sourceFile in files)
                {
                    try
                    {
                        bool fileReady = await WaitForFileReadyAsync(sourceFile);

                        if (!fileReady)
                        {
                            errors++;
                            Log.Warning("File was not ready after waiting: {SourceFile}", sourceFile);
                            continue;
                        }

                        string destinationFile = BuildDestinationPath(sourceFolder, destinationFolder, sourceFile, includeSubfolders);

                        Directory.CreateDirectory(Path.GetDirectoryName(destinationFile));

                        File.Copy(sourceFile, destinationFile, true); // Copy file

                        copied++; // Increase copied count

                        Log.Information("Copy All copied file from {SourceFile} to {DestinationFile}", sourceFile, destinationFile); // Only write to txt log file
                    }
                    catch (Exception ex)
                    {
                        errors++;
                        Log.Error(ex, "Error during Copy All Now for file: {SourceFile}", sourceFile);
                    }
                }

                UpdateStatusLabels(copied, 0, errors);

                AddLog($"Copy All Now completed. Copied: {copied}, Errors: {errors}");
            }
            catch (Exception ex)
            {
                AddLog($"General Copy All Now error: {ex.Message}");
                Log.Error(ex, "General Copy All Now error");
            }
            finally
            {
                _isCopying = false;
            }
        }

        private async Task QueueFilesFromDateAsync(DateTime fromDate)
        {
            try
            {
                string sourceFolder = GetSourceFolderFromUi();
                bool includeSubfolders = GetIncludeSubfoldersFromUi();

                if (!Directory.Exists(sourceFolder))
                {
                    AddLog($"Source folder not found: {sourceFolder}");
                    return;
                }

                SearchOption searchOption = includeSubfolders ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;

                List<string> files = await Task.Run(() =>
                    Directory.EnumerateFiles(sourceFolder, "*.*", searchOption)
                        .Where(file => File.GetCreationTime(file).Date >= fromDate.Date)
                        .ToList()
                );                                                 // Manual scan only when user chooses custom date

                foreach (string file in files)
                {
                    QueueFile(file);                                // Add matching files to queue
                }

                AddLog($"Queued {files.Count} file(s) from {fromDate:dd-MMM-yyyy}.");
            }
            catch (Exception ex)
            {
                AddLog($"Error queueing files from date: {ex.Message}");
                Log.Error(ex, "Error queueing files from date");
            }
        }

        private async Task<bool> WaitForFileReadyAsync(string filePath)
        {
            for (int attempt = 1; attempt <= 10; attempt++)          // Try for about 5 seconds
            {
                try
                {
                    using FileStream stream = new FileStream(
                        filePath,
                        FileMode.Open,
                        FileAccess.Read,
                        FileShare.None
                    );                                               // If this works, file is no longer locked

                    return true;
                }
                catch (IOException)
                {
                    await Task.Delay(500);                           // Wait and try again
                }
                catch (UnauthorizedAccessException)
                {
                    await Task.Delay(500);                           // Wait and try again
                }
            }

            return false;                                            // File stayed locked
        }

        private string BuildDestinationPath(string sourceFolder, string destinationFolder, string sourceFile, bool includeSubfolders)
        {
            if (includeSubfolders)
            {
                string relativePath = Path.GetRelativePath(sourceFolder, sourceFile); // Keep subfolder structure
                return Path.Combine(destinationFolder, relativePath);
            }

            string fileName = Path.GetFileName(sourceFile);           // Copy only filename
            return Path.Combine(destinationFolder, fileName);
        }

        private void ClearPendingQueue()
        {
            while (_pendingFiles.TryDequeue(out _)) { }               // Empty queue
            _pendingFileSet.Clear();                                  // Clear duplicate tracker
        }

        private string GetSourceFolderFromUi()
        {
            string value = "";

            Dispatcher.Invoke(() =>
            {
                value = txtSourceFolder.Text.Trim();                  // Safely read UI from any thread
            });

            return value;
        }

        private string GetDestinationFolderFromUi()
        {
            string value = "";

            Dispatcher.Invoke(() =>
            {
                value = txtDestinationFolder.Text.Trim();             // Safely read UI from any thread
            });

            return value;
        }

        private bool GetIncludeSubfoldersFromUi()
        {
            bool value = false;

            Dispatcher.Invoke(() =>
            {
                value = chkSubfolders.IsChecked == true;              // Safely read checkbox
            });

            return value;
        }

        private void UpdateStatusLabels(int copied, int skipped, int errors)
        {
            Dispatcher.Invoke(() =>
            {
                lblCopied.Text = copied.ToString();                   // Update copied count
                lblSkipped.Text = skipped.ToString();                 // Update skipped count
                lblErrors.Text = errors.ToString();                   // Update error count

                lblLastCopy.Text = DateTime.Now.ToString("dd-MMM-yyyy hh:mm:ss tt"); // Update visible last copy
                dpLastCopy.SelectedDate = DateTime.Now;               // Update hidden/custom date picker too
            });
        }

        private void btnBrowseSource_Click(object sender, RoutedEventArgs e)
        {
            using (Forms.FolderBrowserDialog dialog = new Forms.FolderBrowserDialog()) // Open folder picker
            {
                dialog.Description = "Select Source Folder";

                if (dialog.ShowDialog() == Forms.DialogResult.OK)
                {
                    txtSourceFolder.Text = dialog.SelectedPath;        // Put selected folder into textbox
                }
            }
        }

        private void btnBrowseDestination_Click(object sender, RoutedEventArgs e)
        {
            using (Forms.FolderBrowserDialog dialog = new Forms.FolderBrowserDialog()) // Open folder picker
            {
                dialog.Description = "Select Destination Folder";

                if (dialog.ShowDialog() == Forms.DialogResult.OK)
                {
                    txtDestinationFolder.Text = dialog.SelectedPath;   // Put selected folder into textbox
                }
            }
        }

        private void AddLog(string message)
        {
            string logLine = $"[{DateTime.Now:hh:mm:ss tt}] {message}{Environment.NewLine}";

            Log.Information(message);                                  // Write to Serilog file

            Dispatcher.Invoke(() =>
            {
                txtLogs.AppendText(logLine);                           // Write to UI log box

                if (txtLogs.LineCount > 300)                           // Prevent UI memory growth
                {
                    txtLogs.Clear();
                    txtLogs.AppendText($"[{DateTime.Now:hh:mm:ss tt}] Logs cleared automatically to save memory.{Environment.NewLine}");
                }

                txtLogs.ScrollToEnd();                                 // Scroll to latest log
            });
        }

        private void LoadAppSettings()
        {
            _configuration = new ConfigurationBuilder()
                .SetBasePath(AppDomain.CurrentDomain.BaseDirectory)    // Look beside the .exe
                .AddJsonFile("appsettings.json", optional: false, reloadOnChange: true) // Load config file
                .Build();

            _sourceFolder = _configuration["FileCopySettings:SourceFolder"];             // Read source folder
            _destinationFolder = _configuration["FileCopySettings:DestinationFolder"];   // Read destination folder
            _intervalMinutes = int.Parse(_configuration["FileCopySettings:IntervalMinutes"]); // Read interval

            txtSourceFolder.Text = _sourceFolder;                       // Populate UI source
            txtDestinationFolder.Text = _destinationFolder;             // Populate UI destination
            txtInterval.Text = _intervalMinutes.ToString();             // Populate UI interval

            Log.Logger = new LoggerConfiguration()
                .MinimumLevel.Information()
                .WriteTo.File(
                    _configuration["FileCopySettings:LogPath"],          // Log path from appsettings.json
                    rollingInterval: RollingInterval.Day
                )
                .CreateLogger();

            Log.Information("Application settings loaded.");
        }

        private void ChkUseCustomDate_Changed(object sender, RoutedEventArgs e)
        {
            if (chkUseCustomDate.IsChecked == true)
            {
                dpLastCopy.Visibility = Visibility.Visible;             // Show date picker
                lblLastCopy.Visibility = Visibility.Collapsed;          // Hide label
            }
            else
            {
                dpLastCopy.Visibility = Visibility.Collapsed;           // Hide date picker
                lblLastCopy.Visibility = Visibility.Visible;            // Show label
            }
        }

        protected override void OnClosed(EventArgs e)
        {
            StopTimer();                                                // Clean timer on close
            StopWatcher();                                              // Clean watcher on close
            Log.CloseAndFlush();                                        // Flush logs before exit

            base.OnClosed(e);
        }
    }
}
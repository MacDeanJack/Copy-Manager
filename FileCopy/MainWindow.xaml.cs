using Serilog;
using System;                         // For DateTime and Exception
using System.IO;                      // For file and folder operations
using System.Timers;                  // For ElapsedEventArgs
using System.Windows;                 // For WPF Window and RoutedEventArgs
using System.Windows.Forms;           // For FolderBrowserDialog
using System.Configuration;
using Microsoft.Extensions.Configuration;

namespace FileCopy
{
    public partial class MainWindow : Window
    {
        private System.Timers.Timer _timer;                    // Timer that runs copy every few minutes
        private DateTime _lastCopyTime = DateTime.Now;         // Remembers when the app started / last copied

        private IConfiguration _configuration;
        private string _sourceFolder;
        private string _destinationFolder;
        private int _intervalMinutes;

        public MainWindow()
        {
            InitializeComponent();                             // Loads the UI from MainWindow.xaml

            btnStart.Click += BtnStart_Click;                  // Start button
            btnStop.Click += BtnStop_Click;                    // Stop button
            btnCopyNow.Click += BtnCopyNow_Click;              // Copy immediately button
            btnClearLogs.Click += BtnClearLogs_Click;          // Clear logs button


            LoadAppSettings();

            btnStart.Click += BtnStart_Click;
            btnStop.Click += BtnStop_Click;
            btnCopyNow.Click += BtnCopyNow_Click;
            btnClearLogs.Click += BtnClearLogs_Click;


            Log.Logger = new LoggerConfiguration()
                .MinimumLevel.Information()
                .WriteTo.File(
                    "Logs/filecopy-log-.txt",
                    rollingInterval: RollingInterval.Day
                )
                .CreateLogger();

        }

        private void BtnStart_Click(object sender, RoutedEventArgs e)
        {
            int intervalMinutes = int.Parse(txtInterval.Text);  // Gets minutes from textbox

            _timer = new System.Timers.Timer(intervalMinutes * 60 * 1000); // Converts minutes to milliseconds
            _timer.Elapsed += CopyRecentlyAddedFiles;          // Runs copy method every interval
            _timer.AutoReset = true;                           // Keeps repeating
            _timer.Start();                                    // Starts timer

            lblStatus.Text = "Running";                        // Updates status text
            lblStatus.Foreground = System.Windows.Media.Brushes.Green; // Makes status green

            AddLog("Started copying service.");                // Adds log
        }

        private void BtnStop_Click(object sender, RoutedEventArgs e)
        {
            _timer?.Stop();                                    // Stops timer
            _timer?.Dispose();                                 // Releases timer
            _timer = null;                                     // Clears timer variable

            lblStatus.Text = "Stopped";                        // Updates status text
            lblStatus.Foreground = System.Windows.Media.Brushes.Red; // Makes status red

            AddLog("Stopped copying service.");                // Adds log
        }

        private void BtnCopyNow_Click(object sender, RoutedEventArgs e)
        {
            CopyRecentlyAddedFiles(null, null);                 // Runs copy immediately
        }

        private void BtnClearLogs_Click(object sender, RoutedEventArgs e)
        {
            txtLogs.Clear();                                   // Clears log box
        }

        private void CopyRecentlyAddedFiles(object sender, ElapsedEventArgs e)
        {
            Dispatcher.Invoke(() =>                            // Allows timer to update WPF UI safely
            {
                try
                {
                    string sourceFolder = txtSourceFolder.Text;           // Gets source folder
                    string destinationFolder = txtDestinationFolder.Text; // Gets destination folder

                    if (!Directory.Exists(sourceFolder))                  // Checks source folder exists
                    {
                        AddLog($"Source folder not found: {sourceFolder}");
                        return;
                    }

                    Directory.CreateDirectory(destinationFolder);          // Creates destination if missing

                    int copied = 0;                                      // Count copied files
                    int skipped = 0;                                     // Count skipped files
                    int errors = 0;                                      // Count errors

                    foreach (string sourceFile in Directory.GetFiles(sourceFolder)) // Loops files in source
                    {
                        try
                        {
                            DateTime fileAddedTime = File.GetCreationTime(sourceFile);

                            if (fileAddedTime <= _lastCopyTime)
                            {
                                skipped++;
                                AddLog($"Skipped old file: {Path.GetFileName(sourceFile)}");
                                continue;
                            }

                            string fileName = Path.GetFileName(sourceFile);              // Gets file name
                            string destinationFile = Path.Combine(destinationFolder, fileName); // Builds destination path

                            File.Copy(sourceFile, destinationFile, true); // Copies file, overwrite if same name exists

                            copied++;                                    // Increases copied count
                            AddLog($"Copied new/recent file: {fileName}");
                        }
                        catch (Exception ex)
                        {
                            errors++;                                    // Increases error count
                            AddLog($"Error copying file: {ex.Message}");
                            Log.Error(ex, "Error copying file");
                        }
                    }

                    _lastCopyTime = DateTime.Now;                        // Updates last copy time after checking

                    lblCopied.Text = copied.ToString();                  // Shows copied count
                    lblSkipped.Text = skipped.ToString();                // Shows skipped count
                    lblErrors.Text = errors.ToString();                  // Shows error count
                    lblLastCopy.Text = DateTime.Now.ToString("dd-MMM-yyyy hh:mm:ss tt"); // Shows last copy time

                    AddLog("Copy completed.");                           // Adds final log
                }
                catch (Exception ex)
                {
                    AddLog($"General error: {ex.Message}");              // Catches unexpected errors
                    Log.Error(ex, "Error copying file");
                }
            });
        }

        private void btnBrowseSource_Click(object sender, RoutedEventArgs e)
        {
            using (FolderBrowserDialog dialog = new FolderBrowserDialog()) // Opens folder picker
            {
                dialog.Description = "Select Source Folder";             // Dialog title

                if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                {
                    txtSourceFolder.Text = dialog.SelectedPath;           // Sets selected folder
                }
            }
        }

        private void btnBrowseDestination_Click(object sender, RoutedEventArgs e)
        {
            using (FolderBrowserDialog dialog = new FolderBrowserDialog()) // Opens folder picker
            {
                dialog.Description = "Select Destination Folder";         // Dialog title

                if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                {
                    txtDestinationFolder.Text = dialog.SelectedPath;       // Sets selected folder
                }
            }
        }

        private void AddLog(string message)
        {
            txtLogs.AppendText($"[{DateTime.Now:hh:mm:ss tt}] {message}{Environment.NewLine}");
            txtLogs.ScrollToEnd();

            Log.Information(message);
        }


        private void LoadAppSettings()
        {
            _configuration = new ConfigurationBuilder()
                .SetBasePath(AppDomain.CurrentDomain.BaseDirectory)
                .AddJsonFile("appsettings.json", optional: false, reloadOnChange: true)
                .Build();

            _sourceFolder = _configuration["FileCopySettings:SourceFolder"];
            _destinationFolder = _configuration["FileCopySettings:DestinationFolder"];
            _intervalMinutes = int.Parse(_configuration["FileCopySettings:IntervalMinutes"]);

            txtSourceFolder.Text = _sourceFolder;
            txtDestinationFolder.Text = _destinationFolder;
            txtInterval.Text = _intervalMinutes.ToString();

            Log.Logger = new LoggerConfiguration()
                .MinimumLevel.Information()
                .WriteTo.File(
                    _configuration["FileCopySettings:LogPath"],
                    rollingInterval: RollingInterval.Day
                )
                .CreateLogger();

            Log.Information("Application settings loaded.");
        }
    }
}
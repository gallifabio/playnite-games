using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace LibraryHtmlExporter.Core
{
    /// <summary>
    /// Publishes the page through a private clone kept in the extension's data folder, so the user's
    /// own working copies are never touched. Never force-pushes.
    /// </summary>
    public class GitPublisher
    {
        private static readonly TimeSpan timeout = TimeSpan.FromMinutes(5);
        private readonly string clone;
        private readonly string url;
        private readonly string branchSetting;
        private readonly string subfolder;

        public GitPublisher(string clone, string url, string branch, string subfolder)
        {
            this.clone = clone;
            this.url = url;
            branchSetting = branch ?? string.Empty;
            this.subfolder = (subfolder ?? string.Empty).Replace('\\', '/').Trim('/');
        }

        public static List<string> ValidateTarget(string url, string branch, string subfolder)
        {
            var errors = new List<string>();
            var isSsh = Regex.IsMatch(url, @"^(ssh://)?[A-Za-z0-9_][A-Za-z0-9_.-]*@[A-Za-z0-9][A-Za-z0-9.-]*[:/]\S+$");
            var isHttps = Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && uri.AbsolutePath.Length > 1;
            if (!isSsh && !isHttps)
            {
                errors.Add("URL del repository non valido. Esempi: https://github.com/utente/repo.git oppure git@github.com:utente/repo.git");
            }
            else if (isHttps && uri.UserInfo.Length > 0)
            {
                // A token can stand alone before the "@", where it looks just like a user name.
                errors.Add("Non inserire nome utente, password o token nell'URL del repository: usa le credenziali già configurate in git.");
            }

            if (branch.Length > 0 && (!Regex.IsMatch(branch, @"^[A-Za-z0-9_][A-Za-z0-9_./-]*$") || branch.Contains("..") || branch.EndsWith("/") || branch.EndsWith(".lock")))
            {
                errors.Add("Nome del branch non valido.");
            }

            var parts = subfolder.Split(new[] { '/', '\\' });
            if (subfolder.Length > 0 && parts.Any(p => p.Length == 0 || p == "." || p == ".." ||
                p.Equals(".git", StringComparison.OrdinalIgnoreCase) || p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
            {
                errors.Add("La cartella nel repository deve essere un percorso relativo, ad esempio docs.");
            }

            return errors;
        }

        /// <summary>Returns false when the repository already had this version.</summary>
        public bool Publish(string exportFolder, int gameCount, CancellationToken token)
        {
            if (!Directory.Exists(Path.Combine(clone, ".git")) || Git(token, true, "remote", "get-url", "origin").Output.Trim() != url)
            {
                InitClone(token);
            }

            var branch = branchSetting.Length > 0 ? branchSetting : DefaultBranch(token);
            var tracking = "refs/remotes/origin/" + branch;
            if (Git(token, false, "ls-remote", "origin", "refs/heads/" + branch).Output.Trim().Length > 0)
            {
                Git(token, false, "fetch", "--depth", "1", "origin", $"+refs/heads/{branch}:{tracking}");
                Git(token, false, "checkout", "-f", "-B", branch, tracking);
                Git(token, false, "clean", "-ffdx");
            }
            else
            {
                InitClone(token);
                Git(token, false, "symbolic-ref", "HEAD", "refs/heads/" + branch);
            }

            var target = subfolder.Length > 0 ? Path.Combine(clone, subfolder.Replace('/', Path.DirectorySeparatorChar)) : clone;
            Directory.CreateDirectory(target);
            PageWriter.EnsureReplaceable(target);
            var details = PageWriter.DetailsFiles(target).Concat(PageWriter.DetailsFiles(exportFolder)).Select(Path.GetFileName).Distinct().ToList();
            CopyExport(exportFolder, target);

            var prefix = subfolder.Length > 0 ? subfolder + "/" : string.Empty;
            Git(token, false, "add", "-A", "-f", "--", prefix + PageWriter.PageName);
            foreach (var name in details)
            {
                Git(token, false, "add", "-A", "-f", "--", prefix + name);
            }

            var covers = prefix + PageWriter.CoversFolder;
            if (PageWriter.ThumbnailFiles(target).Count > 0 || Git(token, false, "ls-files", "--", covers).Output.Length > 0)
            {
                Git(token, false, "add", "-A", "-f", "--", covers);
            }

            if (Git(token, true, "diff", "--cached", "--quiet").ExitCode == 0)
            {
                return false;
            }

            Git(token, false, "commit", "-m", $"Aggiorna la libreria Playnite ({gameCount} titoli)");
            Git(token, false, "push", "origin", "HEAD:refs/heads/" + branch);
            return true;
        }

        private static void CopyExport(string source, string target)
        {
            File.Copy(Path.Combine(source, PageWriter.PageName), Path.Combine(target, PageWriter.PageName), true);
            foreach (var old in PageWriter.DetailsFiles(target).Concat(PageWriter.ThumbnailFiles(target)))
            {
                File.Delete(old);
            }

            foreach (var file in PageWriter.DetailsFiles(source))
            {
                File.Copy(file, Path.Combine(target, Path.GetFileName(file)), true);
            }

            foreach (var file in PageWriter.ThumbnailFiles(source))
            {
                var covers = Path.Combine(target, PageWriter.CoversFolder);
                Directory.CreateDirectory(covers);
                File.Copy(file, Path.Combine(covers, Path.GetFileName(file)), true);
            }
        }

        private string DefaultBranch(CancellationToken token)
        {
            var output = Git(token, false, "ls-remote", "--symref", "origin", "HEAD").Output;
            var match = Regex.Match(output, @"^ref: refs/heads/(\S+)\s+HEAD", RegexOptions.Multiline);
            return match.Success ? match.Groups[1].Value : "main";
        }

        private void InitClone(CancellationToken token)
        {
            if (Directory.Exists(clone))
            {
                // Git marks its object files read-only.
                foreach (var file in Directory.GetFiles(clone, "*", SearchOption.AllDirectories))
                {
                    File.SetAttributes(file, FileAttributes.Normal);
                }

                Directory.Delete(clone, true);
            }

            Directory.CreateDirectory(clone);
            Git(token, false, "init", "--quiet");
            Git(token, false, "remote", "add", "origin", url);
        }

        private class GitResult
        {
            public int ExitCode;
            public string Output;
        }

        private GitResult Git(CancellationToken token, bool allowFailure, params string[] args)
        {
            token.ThrowIfCancellationRequested();
            var info = new ProcessStartInfo("git", string.Join(" ", args.Select(Quote)))
            {
                WorkingDirectory = clone,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            // Fail instead of waiting for a password nobody can type.
            info.EnvironmentVariables["GIT_TERMINAL_PROMPT"] = "0";

            var output = new StringBuilder();
            var error = new StringBuilder();
            using (var process = new Process { StartInfo = info })
            {
                process.OutputDataReceived += (_, e) => Append(output, e.Data);
                process.ErrorDataReceived += (_, e) => Append(error, e.Data);
                try
                {
                    process.Start();
                }
                catch (Win32Exception)
                {
                    throw new ExportException("Impossibile avviare git: verifica che sia installato e nel PATH di sistema.");
                }

                process.StandardInput.Close();
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();

                var watch = Stopwatch.StartNew();
                while (!process.WaitForExit(200))
                {
                    if (token.IsCancellationRequested || watch.Elapsed > timeout)
                    {
                        try
                        {
                            process.Kill();
                        }
                        catch (InvalidOperationException)
                        {
                            // Already finished.
                        }

                        token.ThrowIfCancellationRequested();
                        throw new ExportException($"git {args[0]} non ha risposto entro {timeout.TotalMinutes} minuti.");
                    }
                }

                process.WaitForExit();
                if (process.ExitCode != 0 && !allowFailure)
                {
                    throw new ExportException($"git {args[0]} non riuscito: {error.ToString().Trim()}");
                }

                return new GitResult { ExitCode = process.ExitCode, Output = output.ToString() };
            }
        }

        private static void Append(StringBuilder sb, string line)
        {
            if (line != null)
            {
                lock (sb)
                {
                    sb.Append(line).Append('\n');
                }
            }
        }

        // Standard Windows command line quoting.
        private static string Quote(string arg) =>
            "\"" + Regex.Replace(Regex.Replace(arg, @"(\\*)""", "$1$1\\\""), @"(\\+)$", "$1$1") + "\"";
    }
}

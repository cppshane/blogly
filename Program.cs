namespace Blogly
{
    class Program
    {
        static async Task Main(string[] args)
        {
            if (args.Length == 0 || args[0] == "ui" || args[0] == "--port") {
                BloglyWeb.Run(args);
                return;
            }

            string primaryCommand = args[0];

            if (primaryCommand == "listen") {
                string workspaceDir = BloglyCore.DefaultWorkspace;
                if (args.Length >= 3) {
                    workspaceDir = args[2];
                }

                BloglyCore.StartListening(args[1], workspaceDir);
            } else if (primaryCommand == "new") {
                // Title
                Console.Write("Enter Title (e.g. This Is My Post): ");
                string title = Console.ReadLine() ?? "";

                // Uri
                Console.Write("Enter Uri (e.g. this-is-my-post): ");
                string uri = Console.ReadLine() ?? "";

                // Image Uri
                Console.Write("Enter Image Uri (Not necessary):");
                string? image = Console.ReadLine();

                // Video Uri
                Console.Write("Enter Video Uri (format https://www.youtube.com/embed/my_code_here): ");
                string? video = Console.ReadLine();

                // Keywords
                Console.Write("Enter Keywords (comma-separated, special keywords are here and should by typed as seen, spaces etc will be handled appropriately as per platform requirements - vscode): ");
                string keywords = Console.ReadLine() ?? "";
                keywords.Replace("vscode", "vs code");

                // Post Type
                Console.Write("Type (blog or note, default blog): ");
                string type = Console.ReadLine() ?? "";
                if (type == String.Empty) {
                    type = "blog";
                }

                // Preview
                Console.Write("Enter Preview: ");
                string preview = Console.ReadLine() ?? "";

                // Workspace Path
                Console.Write("Workspace Dir (default /home/shane/workspace): ");
                string workspaceDirectory = Console.ReadLine() ?? BloglyCore.DefaultWorkspace;
                if (workspaceDirectory == String.Empty) {
                    workspaceDirectory = BloglyCore.DefaultWorkspace;
                }

                var created = BloglyCore.CreatePost(title, uri, image, video, keywords, type, preview, workspaceDirectory, openInVsCode: true);
                BloglyCore.StartListening((created.SubId ?? 0).ToString(), workspaceDirectory);
            } else if (primaryCommand == "migrate") {
                string localConnectionString = args[1];
                string remoteConnectionString = args[2];
                BloglyCore.Migrate(localConnectionString, remoteConnectionString);
            } else if (primaryCommand == "generate") {
                string connectionString = args[1];
                string routesPath = args[2];
                string sitemapPath = args[3];
                BloglyCore.Generate(connectionString, routesPath, sitemapPath);
            } else if (primaryCommand == "crosspost") {
                string platform = args[1];
                string subIdString = args[2];
                string workspaceDirectory = args[3];
                string? credential1 = null;
                string? credential2 = null;
                if (platform == "medium" || platform == "hashnode") {
                    credential1 = args[4];
                    credential2 = args[5];
                } else if (platform == "dev") {
                    credential1 = args[4];
                }

                await BloglyCore.Crosspost(platform, subIdString, workspaceDirectory, credential1, credential2);
            } else {
                Console.WriteLine("Unknown command. Use listen, new, migrate, generate, crosspost, or ui.");
                Environment.ExitCode = 1;
            }
        }
    }
}

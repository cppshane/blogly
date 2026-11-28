using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Web;
using HtmlAgilityPack;
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;
using Newtonsoft.Json;

namespace Blogly
{
    static class BloglyCore
    {
        internal const string DefaultWorkspace = "/home/shane/workspace";

        private const string LocalConnectionString = "mongodb://shane:password@127.0.0.1:27017/shaneduffy_database?authSource=shaneduffy_database";

        internal static Post CreatePost(
            string title,
            string uri,
            string? image,
            string? video,
            string keywords,
            string type,
            string preview,
            string workspaceDirectory,
            bool openInVsCode)
        {
            keywords.Replace("vscode", "vs code");

            if (type == String.Empty) {
                type = "blog";
            }

            MongoClient dbClient = new MongoClient(LocalConnectionString);
            var sourceCollection = dbClient.GetDatabase("shaneduffy_database").GetCollection<Post>("posts");
            int i = 0;
            while (sourceCollection.Find(post => post.SubId.Equals(i)).FirstOrDefault() != null) {
                i++;
            }
            Console.WriteLine(workspaceDirectory);
            Console.WriteLine(uri);

            var path = Path.Combine(workspaceDirectory, uri + ".html");
            Console.WriteLine(path);
            System.IO.File.Create(path).Close();
            Console.WriteLine($"Created file at: {path}");

            if (openInVsCode) {
                Console.WriteLine($"Opening in VS Code...");
                ProcessStartInfo startInfo = new ProcessStartInfo() { FileName = "/bin/bash" };
                startInfo.RedirectStandardInput = true;
                startInfo.RedirectStandardOutput = true;
                startInfo.CreateNoWindow = true;
                startInfo.UseShellExecute = false;
                Process proc = new Process() { StartInfo = startInfo, };
                proc.Start();
                proc.StandardInput.WriteLine($"code {path} --new-window");
                proc.StandardInput.Flush();
                proc.StandardInput.Close();
            }

            Post post = new Post();
            post.Uri = uri;
            post.SubId = i;
            post.Title = title;
            post.Date = DateTime.Today;
            post.Type = type;
            post.Keywords = keywords.Split(",").ToList();
            post.Preview = preview;
            if (image != null) {
                post.Image = image;
            }
            if (video != null) {
                post.Video = video;
            }
            Console.WriteLine($"New SubId: {i}");
            sourceCollection.InsertOne(post);
            return post;
        }

        internal static void Migrate(string localConnectionString, string remoteConnectionString)
        {
            // Get posts from local database
            Console.WriteLine("Getting posts from source DB...");
            MongoClient localClient = new MongoClient(localConnectionString);
            var localDatabase = localClient.GetDatabase("shaneduffy_database");
            var localSourceCollection = localDatabase.GetCollection<Post>("posts");
            var localPosts = localSourceCollection.Find(p => true).ToList<Post>();

            // Add posts to remote database
            Console.WriteLine("Sending to dest DB...");
            MongoClient remoteClient = new MongoClient(remoteConnectionString);
            var remoteDatabase = remoteClient.GetDatabase("shaneduffy_database");
            var remoteSourceCollection = remoteDatabase.GetCollection<Post>("posts");
            var remotePosts = remoteSourceCollection.Find(p => true).ToList<Post>();

            // Add all posts that don't currently exist within remote database
            var postsToAdd = localPosts.Where(l => !remotePosts.Select(r => r.Id).Contains(l.Id));
            remoteSourceCollection.InsertMany(postsToAdd);
        }

        internal static void Generate(string connectionString, string routesPath, string sitemapPath)
        {
            // Get posts from local database
            MongoClient localClient = new MongoClient(connectionString);
            var localDatabase = localClient.GetDatabase("shaneduffy_database");
            var localSourceCollection = localDatabase.GetCollection<Post>("posts");
            var localPosts = localSourceCollection.Find(p => true).ToList<Post>();

            // Write routes file
            string routesContent = String.Empty;
            foreach (var post in localPosts) {
                if (post.Type.Equals("blog") && post.Uri != null && post.Uri != "") {
                    routesContent += $"/blog/{post.Uri}";
                } else if (post.Type.Equals("notes")) {
                    routesContent += $"/notes/{post.Uri}j";
                }
                routesContent += Environment.NewLine;
            }
            File.WriteAllText(routesPath, routesContent);

            // Write sitemap file
            string sitemapContent = String.Empty;
            sitemapContent += "<?xml version=\"1.0\" encoding=\"UTF-8\"?>" + Environment.NewLine;
            sitemapContent += "<urlset xlmns=\"http://www.sitemaps.org/schemas/sitemap/0.9\">" + Environment.NewLine;
            foreach (var post in localPosts) {
                sitemapContent += "  <url>" + Environment.NewLine;
                if (post.Type.Equals("blog")) {
                    sitemapContent += "    <loc>" + $"https://shaneduffy.io/blog/{post.Uri}" + "</loc>" + Environment.NewLine;
                } else if (post.Type.Equals("notes")) {
                    sitemapContent += "    <loc>" + $"https://shaneduffy.io/notes/{post.Uri}" + "</loc>" + Environment.NewLine;
                }
                sitemapContent += "    <lastmod>" + post.Date.ToString("yyyy-MM-dd") + "</lastmod>" + Environment.NewLine;
                sitemapContent += "  </url>" + Environment.NewLine;
            }
            sitemapContent += "</urlset>";
            File.WriteAllText(sitemapPath, sitemapContent);
        }

        internal static async Task<string> Crosspost(string platform, string subIdString, string workspaceDirectory, string? credential1, string? credential2)
        {
            string connectionString = LocalConnectionString;
            int subId = Int32.Parse(subIdString);

            Console.WriteLine("Connecting to database...");
            MongoClient dbClient = new MongoClient(connectionString);
            var sourceCollection = dbClient.GetDatabase("shaneduffy_database").GetCollection<Post>("posts");
            Post post = sourceCollection.Find(post => post.SubId.Equals(subId)).FirstOrDefault();

            if (post == null) {
                Console.WriteLine("Post not found");
                return "Post not found";
            }

            if (post.Title == null || post.Preview == null || post.Uri == null) {
                Console.WriteLine("Post has fields that should not be null.");
                return "Post has fields that should not be null.";
            }

            string canonUri = "https://shaneduffy.io/blog/" + post.Uri;
            var htmlFilePath = Path.Combine(workspaceDirectory, post.Uri + ".html");

            // Keyword limit 4 for every platform
            var keywords = post.Keywords?.Take(4).ToList() ?? new List<string>();

            if (platform == "medium") {
                string mediumUserId = credential1 ?? "";
                string mediumToken = credential2 ?? "";

                var mediumMarkdown = GetMarkdown(htmlFilePath.ToString(), post.Preview, post.Title, post.Image, post.Video, MarkdownType.Medium);
                return await CreateMediumPost(mediumUserId, mediumToken, post.Title, mediumMarkdown, keywords.Select(o => o.Replace("vs code", "vscode")).ToList(), canonUri);
            } else if (platform == "hashnode") {
                string publicationId = credential1 ?? "";
                string hashnodeToken = credential2 ?? "";

                var hashnodeMarkdown = GetMarkdown(htmlFilePath.ToString(), post.Preview, post.Title, post.Image, post.Video, MarkdownType.Hashnode);
                return await CreateHashnodePost(hashnodeToken, publicationId, post.Title, post.Uri, hashnodeMarkdown, keywords, canonUri, post.Image);
            } else if (platform == "dev") {
                string devToken = credential1 ?? "";

                var devMarkdown = GetMarkdown(htmlFilePath.ToString(), post.Preview, post.Title, post.Image, post.Video, MarkdownType.Dev);
                return await CreateDevPost(devToken, post.Title, devMarkdown, post.Keywords, canonUri, post.Image);
            }

            return "Unknown platform. Use medium, dev, or hashnode.";
        }

        internal static void StartListening(string subIdString, string workspaceDirectory, CancellationToken cancellationToken = default, Action<string>? onLog = null, Action? onSynced = null, TimeSpan? serverSelectionTimeout = null)
        {
            string connectionString = LocalConnectionString;
            int subId = Int32.Parse(subIdString);

            Log("Connecting to database...");
            MongoClient dbClient = CreateClient(connectionString, serverSelectionTimeout);
            var sourceCollection = dbClient.GetDatabase("shaneduffy_database").GetCollection<Post>("posts");
            Post post = sourceCollection.Find(post => post.SubId.Equals(subId)).FirstOrDefault();

            string? previousContent = null;

            Log("Attempting to read file...");
            while (previousContent == null) {
                if (cancellationToken.IsCancellationRequested) return;
                try {
                    previousContent = File.ReadAllText(Path.Combine(workspaceDirectory, post.Uri + ".html"));
                } catch (Exception e) {
                    Console.WriteLine(e.Message);
                    onLog?.Invoke(e.Message);
                }
                Thread.Sleep(500);
            }

            Log("Listening for file changes...");
            while (true) {
                if (cancellationToken.IsCancellationRequested) return;
                try {
                    string newContent = File.ReadAllText(Path.Combine(workspaceDirectory, post.Uri + ".html"));
                    if (newContent != previousContent) {
                        Log("Changes detected!");

                        // Get Post again in case any of the peripheral fields were manually updated during editing
                        post = sourceCollection.Find(post => post.SubId.Equals(subId)).FirstOrDefault();
                        post.Content = newContent;

                        sourceCollection.FindOneAndDelete(o => o.Id.Equals(post.Id));
                        sourceCollection.InsertOne(post);
                        previousContent = newContent;
                        onSynced?.Invoke();
                    }
                } catch (Exception e) {}

                Thread.Sleep(500);
            }

            void Log(string message)
            {
                Console.WriteLine(message);
                onLog?.Invoke(message);
            }
        }

        internal static List<Post> ListLocalPosts(TimeSpan serverSelectionTimeout)
        {
            var sourceCollection = LocalCollection(serverSelectionTimeout);
            return sourceCollection.Find(p => true).ToList()
                .OrderByDescending(post => post.SubId)
                .ToList();
        }

        internal static Post? FindLocalPost(int subId, TimeSpan serverSelectionTimeout)
        {
            var sourceCollection = LocalCollection(serverSelectionTimeout);
            return sourceCollection.Find(post => post.SubId.Equals(subId)).FirstOrDefault();
        }

        internal static string PublicError(Exception exception)
        {
            return Sanitize(exception.Message);
        }

        internal static string Sanitize(string? text)
        {
            if (string.IsNullOrEmpty(text)) {
                return "Request failed.";
            }

            var cleaned = Regex.Replace(text, @"mongodb(\+srv)?://\S+", "mongodb://(redacted)");
            if (Uri.TryCreate(LocalConnectionString, UriKind.Absolute, out var connectionUri) && !string.IsNullOrEmpty(connectionUri.UserInfo)) {
                var parts = connectionUri.UserInfo.Split(':', 2);
                if (parts.Length == 2 && parts[1].Length > 0) {
                    cleaned = cleaned.Replace(parts[1], "(redacted)");
                }
            }

            if (cleaned.Length > 600) {
                cleaned = cleaned.Substring(0, 600);
            }
            return cleaned;
        }

        private static IMongoCollection<Post> LocalCollection(TimeSpan serverSelectionTimeout)
        {
            var client = CreateClient(LocalConnectionString, serverSelectionTimeout);
            return client.GetDatabase("shaneduffy_database").GetCollection<Post>("posts");
        }

        private static MongoClient CreateClient(string connectionString, TimeSpan? serverSelectionTimeout)
        {
            if (serverSelectionTimeout == null) {
                return new MongoClient(connectionString);
            }

            var settings = MongoClientSettings.FromConnectionString(connectionString);
            settings.ServerSelectionTimeout = serverSelectionTimeout.Value;
            return new MongoClient(settings);
        }

        private static async Task<string> CreateHashnodePost(string hashnodeToken, string publicationId, string title, string slug, string markdownContent, List<string> tags, string canonUri, string image) {
            var httpClient = new HttpClient();
            httpClient.DefaultRequestHeaders.Add("Authorization", hashnodeToken);

            // ew graphql
            var jsonString = JsonConvert.SerializeObject(new {
                query = "mutation CreatePublicationStory {createPublicationStory(publicationId: \"" + publicationId + "\", input: { " +
                    "title: \"" + title + "\", " +
                    "slug: \"" + slug + "\", " +
                    ((image != null && image != String.Empty) ? "coverImageURL: \"" + image + "\", " : String.Empty) +
                    "isRepublished: { originalArticleURL: \"" + canonUri + "\" }," +
                    "contentMarkdown: \"" +  HttpUtility.JavaScriptStringEncode(markdownContent) + "\", " +
                    "tags: []" +
                    "}) {code,success,message}}"
            });
            var result = await httpClient.PostAsync("https://api.hashnode.com", new StringContent(jsonString, Encoding.UTF8, "application/json"));

            string message;
            if (result.IsSuccessStatusCode) {
                message = "Successfully uploaded to Hashnode. ADD TAGS on hashnode.";
            } else {
                message = "Failed to upload to Hashnode. Response Status Code: " + result.StatusCode + ", Response Message: " + (await result.Content.ReadAsStringAsync());
            }
            Console.WriteLine(message);
            return message;
        }

        private static async Task<string> CreateMediumPost(string mediumUserId, string mediumToken, string title, string markdownContent, List<string> tags, string canonUri) {
            var httpClient = new HttpClient();
            httpClient.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", mediumToken);

            var jsonString = JsonConvert.SerializeObject(new {
                title = title,
                contentFormat = "markdown",
                content = markdownContent,
                tags = tags,
                canonicalUrl = canonUri,
                publishStatus = "draft",
                notifyFollowers = true
            });
            var body = new StringContent(jsonString, Encoding.UTF8, "application/json");
            var result = await httpClient.PostAsync("https://api.medium.com/v1/users/" + mediumUserId + "/posts", body);

            string message;
            if (result.IsSuccessStatusCode) {
                message = "Successfully uploaded to Medium. DRAFT ONLY. Ensure code snippets are highlighted before publish.";
            } else {
                message = "Failed to upload to Medium. Response Status Code: " + result.StatusCode + ", Response Message: " + (await result.Content.ReadAsStringAsync());
            }
            Console.WriteLine(message);
            return message;
        }

        private static async Task<string> CreateDevPost(string devToken, string title, string markdownContent, List<string> tags, string canonUri, string image) {
            var httpClient = new HttpClient();
            httpClient.DefaultRequestHeaders.Add("api-key", devToken);
            httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Macintosh; Intel Mac OS X 13_1) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/108.0.0.0 Safari/537.36");

            var jsonString = JsonConvert.SerializeObject(new {
                article = new {
                    title = title,
                    body_markdown = markdownContent,
                    tags = tags,
                    canonical_url = canonUri,
                    published = true,
                    main_image = image
                }
            });
            var body = new StringContent(jsonString, Encoding.UTF8, "application/json");
            var result = await httpClient.PostAsync("https://dev.to/api/articles", body);

            string message;
            if (result.IsSuccessStatusCode) {
                message = "Successfully uploaded to DEV.";
            } else {
                message = "Failed to upload to DEV. Response Status Code: " + result.StatusCode + ", Response Message: " + (await result.Content.ReadAsStringAsync());
            }
            Console.WriteLine(message);
            return message;
        }

        private static string GetMarkdown(string htmlFilePath, string previewText, string title, string image, string video, MarkdownType type) {
            HtmlDocument document = new HtmlDocument();
            document.LoadHtml(File.ReadAllText(htmlFilePath));

            string markdown = String.Empty;

            if (type == MarkdownType.Medium) {
                if (image != null && image != String.Empty) {
                    markdown += $"![Title Image]({image})" + Environment.NewLine;
                }
                markdown += "# " + title + Environment.NewLine;
            }

            // Add preview
            markdown += ">" + previewText + Environment.NewLine + Environment.NewLine;

            // Add video
            if (video != null && video != String.Empty) {
                if (type == MarkdownType.Dev) {
                    markdown += "{% embed " + video + " %}" + Environment.NewLine + Environment.NewLine;
                } else if (type == MarkdownType.Hashnode) {
                    markdown += "%[" + video + "]" + Environment.NewLine + Environment.NewLine;
                } else if (type == MarkdownType.Medium) {
                    markdown += "<iframe src=\"" + video + "\" allowfullscreen></iframe>" + Environment.NewLine + Environment.NewLine;
                }
            }

            // Add content
            var nodes = document.DocumentNode.ChildNodes;
            foreach (var node in nodes) {
                if (node.Name == "p"
                || node.Name == "h1"
                || node.Name == "h2"
                || node.Name == "h3"
                || node.Name == "h4") {
                    var innerNodes = node.ChildNodes;

                    if (node.Name == "h1") {
                        markdown += "# ";
                    } else if (node.Name == "h2") {
                        markdown += "## ";
                    } else if (node.Name == "h3") {
                        markdown += "### ";
                    } else if (node.Name == "h4") {
                        markdown += "#### ";
                    }

                    markdown += ProcessChildNodes(innerNodes);
                } else if (node.Name == "ul") { // <ul>
                    foreach (var liNode in node.ChildNodes) {
                        if (liNode.Name == "li") {
                            markdown += "* " + ProcessChildNodes(liNode.ChildNodes) + Environment.NewLine;
                        }
                    }
                } else if (node.Name == "ol") { // <ol>
                    int itemNumber = 1;
                    foreach (var liNode in node.ChildNodes) {
                        if (liNode.Name == "li") {
                            markdown += $"{itemNumber}. " + ProcessChildNodes(liNode.ChildNodes) + Environment.NewLine;
                            itemNumber++;
                        }
                    }
                } else if (node.Name == "pre" && node.FirstChild.Name == "code") { // <pre><code>
                    var codelang = node.FirstChild.Attributes["codelang"]?.Value ?? String.Empty;
                    markdown += "```" + codelang + Environment.NewLine;
                    markdown += WebUtility.HtmlDecode(node.FirstChild.InnerText) + Environment.NewLine;
                    markdown += "```";
                } else if (node.Name == "img") { // <img>
                    markdown += $"![{node.Attributes["alt"]?.Value ?? String.Empty}]({node.Attributes["src"].Value})";
                } else if (node.Name == "a" && node.FirstChild.Name == "img") { // <a><img>
                    markdown += $"![{node.FirstChild.Attributes["alt"]?.Value ?? String.Empty}]({node.FirstChild.Attributes["src"].Value})";
                }

                markdown += Environment.NewLine;
            }

            return markdown;
        }

        private static string ProcessChildNodes(HtmlNodeCollection childNodes) {
            string result = String.Empty;
            foreach (var innerNode in childNodes) {
                if (innerNode.Name == "#text") {
                    result += innerNode.InnerText;
                } else if (innerNode.Name == "a") {
                    result += $"[{innerNode.InnerText}]({innerNode.Attributes["href"].Value})";
                } else if (innerNode.Name == "span" && innerNode.HasClass("text-italic")) {
                    result += $"*{innerNode.InnerText}*";
                } else if (innerNode.Name == "span" && innerNode.HasClass("text-code")) {
                    result += $"`{innerNode.InnerText}`";
                } else if (innerNode.Name == "strong") {
                    result += $"**{innerNode.InnerText}**";
                }
            }
            return result;
        }

        private enum MarkdownType {
            Dev,
            Hashnode,
            Medium
        }
    }

    public class Post {
        [BsonId]
        [BsonRepresentation(BsonType.ObjectId)]
        public string? Id { get; set; }
        [BsonElement("sub_id")]
        public int? SubId { get; set; }
        [BsonElement("uri")]
        public string? Uri { get; set; }
        [BsonElement("title")]
        public string? Title { get; set; }
        [BsonElement("type")]
        public string? Type { get; set; }
        [BsonElement("image")]
        public string? Image { get; set; }
        [BsonElement("video")]
        public string? Video { get; set; }
        [BsonElement("preview")]
        public string? Preview { get; set; }
        [BsonElement("content")]
        public string? Content { get; set; }
        [BsonElement("date")]
        public DateTime Date { get; set; }
        [BsonElement("keywords")]
        public List<string>? Keywords { get; set; }
    }
}

namespace DevToolsHub.Repos.Core;

/// <summary>
/// A short piece of code for the rules and options that have none in <see cref="EditorConfigRules"/>: what the rule
/// reports and, after //, what to write instead. An entry starts with @ID and goes on until the next one.
/// </summary>
internal static class EditorConfigExamples
{
    /// <summary>The example of a rule ID (CA1000) or of an option's name, or null.</summary>
    public static string? For(string id) => s_all.Value.GetValueOrDefault(id);

    public static IEnumerable<string> Ids => s_all.Value.Keys;

    private static readonly Lazy<Dictionary<string, string>> s_all = new(() =>
    {
        var all = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var text in new[] { Design, Reliability, Security, CodeStyle, StyleCop, Options })
        {
            foreach (var entry in ("\n" + text.ReplaceLineEndings("\n")).Split("\n@", StringSplitOptions.RemoveEmptyEntries))
            {
                var space = entry.IndexOfAny([' ', '\n']);
                all.Add(entry[..space], OnTwoLines(entry[(space + 1)..].TrimEnd('\n')));
            }
        }

        return all;
    });

    /// <summary>A one-line example with its comment under the code, so it fits a narrow panel.</summary>
    private static string OnTwoLines(string code)
    {
        var comment = code.IndexOf(" // ", StringComparison.Ordinal);
        return comment < 0 || code.Contains('\n', StringComparison.Ordinal) ? code : $"{code[..comment]}\n{code[(comment + 1)..]}";
    }

    private const string Design = """"
        @CA1000 class Shelf<T> { public static Shelf<T> Create() => new(); } // move Create to a non-generic Shelf
        @CA1001 class Shop { private readonly HttpClient _client = new(); } // Shop should implement IDisposable
        @CA1003 public event SoldHandler Sold; // public event EventHandler<SoldEventArgs> Sold;
        @CA1005 class Catalog<TBook, TAuthor, TShelf> { } // two type parameters at most
        @CA1008 enum Genre { Novel = 1, Essay = 2 } // add None = 0
        @CA1010 class Shelf : IEnumerable { } // also IEnumerable<Book>
        @CA1012 abstract class Item { public Item() { } } // protected Item()
        @CA1014 [assembly: CLSCompliant(true)] // missing in the assembly
        @CA1016 [assembly: AssemblyVersion("1.0.0.0")] // missing in the assembly
        @CA1017 [assembly: ComVisible(false)] // missing in the assembly
        @CA1018 class IsbnAttribute : Attribute { } // add [AttributeUsage(AttributeTargets.Property)]
        @CA1019 class IsbnAttribute(string code) : Attribute { } // add public string Code { get; } = code;
        @CA1021 public void Find(int id, out Book book) // return the Book
        @CA1024 public int GetPages() => _pages; // public int Pages => _pages;
        @CA1027 enum Format { None = 0, Paper = 1, Audio = 2, Ebook = 4 } // add [Flags]
        @CA1028 enum Genre : byte { Novel, Essay } // enum Genre { Novel, Essay }
        @CA1030 public void RaiseSold() { } // public event EventHandler Sold;
        @CA1032 class StockException : Exception { } // add the (), (string) and (string, Exception) constructors
        @CA1033 public class Shop : IStore { void IStore.Open() { } } // a derived class can't call Open
        @CA1034 public class Shop { public class Shelf { } } // move Shelf out of Shop
        @CA1036 class Isbn : IComparable<Isbn> { } // also override Equals and add ==, !=, <, >
        @CA1040 public interface IBook { } // give it members, or use an attribute
        @CA1041 [Obsolete] public void Sell() { } // [Obsolete("Use SellAsync.")]
        @CA1043 public Book this[Shelf shelf] => Find(shelf); // index by string or int
        @CA1044 public string Pin { set => _pin = value; } // add a getter, or a SetPin method
        @CA1045 public void Rename(ref string title) // return the new title
        @CA1046 class Book { public static bool operator ==(Book a, Book b) => a.Id == b.Id; } // use Equals
        @CA1047 sealed class Shop { protected void Open() { } } // private void Open()
        @CA1050 public class Book { } // outside any namespace: add namespace Bookstore;
        @CA1052 public class Prices { public static decimal Vat => 0.06m; } // public static class Prices
        @CA1053 public class Prices { public Prices() { } public static decimal Vat => 0.06m; } // no constructor
        @CA1054 public void Open(string url) { } // public void Open(Uri url)
        @CA1055 public string GetCoverUrl() // public Uri GetCoverUrl()
        @CA1056 public string CoverUrl { get; set; } // public Uri CoverUrl { get; set; }
        @CA1058 class StockException : ApplicationException { } // : Exception
        @CA1060 class Shop { [DllImport("user32.dll")] static extern bool MessageBeep(uint type); } // in a class NativeMethods
        @CA1061 class Shop { public void Add(string title) { } }
        class BigShop : Shop { public void Add(object title) { } } // hides Add(string)
        @CA1063 public void Dispose() { _file.Close(); } // Dispose(true); GC.SuppressFinalize(this);
        @CA1064 internal class StockException : Exception { } // public class StockException
        @CA1065 public override string ToString() => throw new InvalidOperationException(); // return a text
        @CA1066 struct Isbn { public override bool Equals(object obj) => ...; } // struct Isbn : IEquatable<Isbn>
        @CA1067 class Isbn : IEquatable<Isbn> { public bool Equals(Isbn other) => ...; } // also override Equals(object)
        @CA1068 Task LoadAsync(CancellationToken token, int id) // LoadAsync(int id, CancellationToken token)
        @CA1069 enum Genre { Novel = 1, Essay = 1 } // Essay = 2
        @CA1070 public virtual event EventHandler Sold; // public event EventHandler Sold;
        @CA1200 /// <see cref="T:Bookstore.Book"/> // <see cref="Bookstore.Book"/>
        @CA1303 Console.WriteLine("Sold out"); // Console.WriteLine(Resources.SoldOut);
        @CA1308 var key = title.ToLowerInvariant(); // title.ToUpperInvariant()
        @CA1309 string.Equals(a, b, StringComparison.InvariantCulture) // StringComparison.Ordinal
        @CA1310 title.StartsWith("The") // title.StartsWith("The", StringComparison.Ordinal)
        @CA1311 title.ToUpper() // title.ToUpperInvariant()
        @CA1401 [DllImport("user32.dll")] public static extern bool MessageBeep(uint type); // private or internal
        @CA1417 static extern void Read([Out] string title); // don't use [Out] with a string: char[] or a buffer
        @CA1418 [SupportedOSPlatform("window")] // "windows"
        @CA1419 public class FileHandle : SafeHandle { private FileHandle() ... } // public FileHandle()
        @CA1420 [DllImport("shop", SetLastError = true)] // needs runtime marshalling, which the assembly disables
        @CA1421 Marshal.SizeOf<Isbn>() // sizeof(Isbn), when the assembly disables runtime marshalling
        @CA1422 [SupportedOSPlatform("windows10.0")] void Print() => OldApi(); // OldApi is obsolete on windows10.0
        @CA1501 class A : B { } // more than five base classes up the tree
        @CA1502 if (a) { } else if (b) { } else if (c) { } ... // over 25 paths in a method: split it
        @CA1505 void DoEverything() { /* hundreds of lines */ } // maintainability index too low: split it
        @CA1506 class Shop { /* uses 100 other types */ } // too many types: split the class
        @CA1507 throw new ArgumentNullException("book"); // nameof(book)
        @CA1508 if (book != null) { if (book == null) { } } // the inner test is always false
        @CA1509 # CodeMetricsConfig.txt
        CA1502(Metod): 25 // CA1502(Method): 25
        @CA1510 if (book is null) throw new ArgumentNullException(nameof(book)); // ArgumentNullException.ThrowIfNull(book);
        @CA1511 if (string.IsNullOrEmpty(title)) throw new ArgumentException("", nameof(title)); // ArgumentException.ThrowIfNullOrEmpty(title);
        @CA1512 if (pages < 0) throw new ArgumentOutOfRangeException(nameof(pages)); // ArgumentOutOfRangeException.ThrowIfNegative(pages);
        @CA1513 if (_disposed) throw new ObjectDisposedException(GetType().Name); // ObjectDisposedException.ThrowIf(_disposed, this);
        @CA1514 title.Substring(4, title.Length - 4) // title.Substring(4)
        @CA1515 public class Program { } // internal class Program, in an application
        @CA1516 Sse.Add(left, right) // left + right, with Vector128<float>
        @CA1517 static int Sum(Span<int> pages) // ReadOnlySpan<int>: nothing writes to it
        @CA1700 enum Genre { Novel, Reserved1 } // add the value when it is needed
        @CA1707 public void Sell_Book() { } // SellBook
        @CA1708 public int Pages; public int pages; // names that differ by more than case
        @CA1710 class Books : List<Book> { } // class BookCollection
        @CA1711 class BookCollection { } // it isn't a collection: class BookList, Books...
        @CA1712 enum Genre { GenreNovel, GenreEssay } // enum Genre { Novel, Essay }
        @CA1713 public event EventHandler BeforeSell; // public event EventHandler Selling;
        @CA1714 [Flags] enum Format { Paper = 1, Audio = 2 } // enum Formats
        @CA1715 interface Store { } // interface IStore
        class Shelf<Item> { } // class Shelf<TItem>
        @CA1716 public void Get() { } // Get is a keyword in Visual Basic: public void Load()
        @CA1717 enum Genres { Novel, Essay } // enum Genre
        @CA1720 public void Find(int intValue) // Find(int id)
        @CA1721 public int Pages { get; } public int GetPages() => 0; // keep one of them
        @CA1724 public class Text { } // same name as the namespace System.Text
        @CA1725 public override void Sell(Book b) { } // Sell(Book book), as in the base class
        @CA1727 logger.LogInformation("Sold {title}", title); // {Title}
        @CA1801 void Sell(Book book, int copies) => Ship(book); // copies is never used
        @CA1802 private static readonly int s_max = 10; // private const int Max = 10;
        @CA1810 static Shop() { s_count = 10; } // private static int s_count = 10;
        @CA1812 internal class OldShop { } // nothing creates it: remove it
        @CA1813 public class IsbnAttribute : Attribute { } // public sealed class
        @CA1814 var shelves = new int[3, 4]; // int[][] when the rows have different lengths
        @CA1815 public struct Isbn { public string Code; } // override Equals and add == and !=
        @CA1816 public void Dispose() => Dispose(true); // then GC.SuppressFinalize(this);
        @CA1819 public Book[] Books { get; } // public IReadOnlyList<Book> Books { get; }
        @CA1820 if (title == "") // if (title.Length == 0), or string.IsNullOrEmpty(title)
        @CA1821 ~Shop() { } // remove it
        @CA1823 private int _unused; // remove it
        @CA1824 [assembly: NeutralResourcesLanguage("en")] // missing in the assembly
        @CA1825 return new Book[0]; // Array.Empty<Book>() or []
        @CA1826 books.First() // books[0], when books is a list
        @CA1827 if (books.Count() > 0) // if (books.Any())
        @CA1828 if (await query.CountAsync() > 0) // if (await query.AnyAsync())
        @CA1829 books.Count() // books.Count
        @CA1830 text.Append(pages.ToString()); // text.Append(pages);
        @CA1831 ReadOnlySpan<char> start = title[0..3]; // title.AsSpan(0, 3)
        @CA1832 ReadOnlySpan<byte> start = bytes[0..3]; // bytes.AsSpan(0, 3)
        @CA1833 Span<byte> start = bytes[0..3]; // bytes.AsSpan(0, 3): bytes[0..3] is a copy
        @CA1834 text.Append(","); // text.Append(',');
        @CA1835 await stream.ReadAsync(buffer, 0, buffer.Length); // stream.ReadAsync(buffer.AsMemory())
        @CA1836 if (queue.Count == 0) // if (queue.IsEmpty)
        @CA1837 Process.GetCurrentProcess().Id // Environment.ProcessId
        @CA1838 static extern int GetName(StringBuilder name, int size); // char[] name
        @CA1839 Process.GetCurrentProcess().MainModule.FileName // Environment.ProcessPath
        @CA1840 Thread.CurrentThread.ManagedThreadId // Environment.CurrentManagedThreadId
        @CA1841 prices.Keys.Contains(isbn) // prices.ContainsKey(isbn)
        @CA1842 await Task.WhenAll(load); // await load;
        @CA1843 Task.WaitAll(load); // load.Wait();
        @CA1844 class CoverStream : Stream { public override Task<int> ReadAsync(byte[] ...) } // also the Memory<byte> overload
        @CA1845 "The " + title.Substring(4) // string.Concat("The ", title.AsSpan(4))
        @CA1846 int.Parse(isbn.Substring(3)) // int.Parse(isbn.AsSpan(3))
        @CA1847 title.Contains("a") // title.Contains('a')
        @CA1848 logger.LogInformation("Sold {Title}", title); // a [LoggerMessage] partial method
        @CA1849 async Task LoadAsync() { File.ReadAllText(path); } // await File.ReadAllTextAsync(path);
        @CA1850 sha.ComputeHash(bytes) // SHA256.HashData(bytes)
        @CA1851 if (query.Any()) { foreach (var book in query) { } } // runs twice: var books = query.ToList();
        @CA1852 internal class Shop { } // internal sealed class Shop
        @CA1853 if (prices.ContainsKey(isbn)) prices.Remove(isbn); // prices.Remove(isbn);
        @CA1855 span.Fill(0); // span.Clear();
        @CA1856 void Shift([ConstantExpected(Min = 9, Max = 1)] int bits) // Min is over Max
        @CA1857 Shift(value, bits) // bits is [ConstantExpected]: pass 3, not a variable
        @CA1858 title.IndexOf("The") == 0 // title.StartsWith("The")
        @CA1859 private IList<Book> Load() => new List<Book>(); // private List<Book> Load()
        @CA1861 title.Split(new[] { ',', ';' }) // a static readonly char[] field
        @CA1862 a.ToLower() == b.ToLower() // a.Equals(b, StringComparison.OrdinalIgnoreCase)
        @CA1863 string.Format(culture, format, title) // CompositeFormat.Parse(format), kept in a static field
        @CA1864 if (!prices.ContainsKey(isbn)) prices.Add(isbn, 10); // prices.TryAdd(isbn, 10);
        @CA1865 title.StartsWith("T", StringComparison.Ordinal) // title.StartsWith('T')
        @CA1866 title.StartsWith("T") // title.StartsWith('T')
        @CA1867 title.EndsWith("s", StringComparison.InvariantCulture) // title.EndsWith('s')
        @CA1868 if (!set.Contains(isbn)) set.Add(isbn); // set.Add(isbn);
        @CA1869 JsonSerializer.Serialize(book, new JsonSerializerOptions { WriteIndented = true }) // a static readonly field
        @CA1870 title.AsSpan().IndexOfAny("aeiouAEIOU") // a static SearchValues<char> field
        @CA1871 int? pages = 10; ArgumentNullException.ThrowIfNull(pages); // boxes it: if (pages is null) throw ...
        @CA1872 BitConverter.ToString(hash).Replace("-", "") // Convert.ToHexString(hash)
        @CA1873 logger.LogDebug("Books: {Books}", Describe(books)); // inside if (logger.IsEnabled(LogLevel.Debug))
        @CA1874 regex.Match(isbn).Success // regex.IsMatch(isbn)
        @CA1875 regex.Matches(text).Count // regex.Count(text)
        @CA1876 foreach (var book in books.AsParallel()) { } // it still runs one at a time: remove AsParallel()
        @CA1877 Path.Combine(Path.Combine(root, "books"), name) // Path.Combine(root, "books", name)
        @CA1878 private static readonly byte[] s_magic = [0x50, 0x4B]; // private static ReadOnlySpan<byte> Magic => [0x50, 0x4B];
        """";

    private const string Reliability = """"
        @CA2002 lock ("books") { } // private readonly Lock _lock = new();
        @CA2008 Task.Factory.StartNew(Load); // pass TaskScheduler.Default, or use Task.Run(Load)
        @CA2009 immutableBooks.ToImmutableList() // it is already an ImmutableList<Book>
        @CA2011 public int Pages { set => Pages = value; } // calls itself: _pages = value
        @CA2012 var load = LoadAsync(); await load; await load; // await a ValueTask only once
        @CA2013 ReferenceEquals(1, 1) // always false for value types: use ==
        @CA2014 while (more) { Span<byte> buffer = stackalloc byte[256]; } // move it before the loop
        @CA2015 class Pool : MemoryManager<byte> { ~Pool() { } } // remove the finalizer
        @CA2016 async Task LoadAsync(CancellationToken token) { await ReadAsync(); } // ReadAsync(token)
        @CA2017 logger.LogInformation("Sold {Title} for {Price}", title); // two placeholders, one argument
        @CA2018 Buffer.BlockCopy(source, 0, target, 0, source.Length); // source.Length * sizeof(int), for an int[]
        @CA2019 [ThreadStatic] private static int t_count = 1; // only the first thread gets 1: set it in the code
        @CA2020 (IntPtr)longValue // it no longer throws on overflow: checked((IntPtr)longValue)
        @CA2021 new[] { 1, 2 }.Cast<string>() // an int is never a string
        @CA2022 stream.Read(buffer, 0, buffer.Length); // may read less: stream.ReadExactly(buffer)
        @CA2023 logger.LogInformation("Sold {Title", title); // "Sold {Title}"
        @CA2024 while (!reader.EndOfStream) { await reader.ReadLineAsync(); } // while (await reader.ReadLineAsync() is { } line)
        @CA2025 using var stream = File.OpenRead(path); return ReadAsync(stream); // return await ReadAsync(stream);
        @CA2026 JsonDocument.Parse(json).RootElement // JsonElement.Parse(json)
        @CA2027 await Task.WhenAny(load, Task.Delay(5000)); // pass Task.Delay a token and cancel it when load wins
        @CA2028 if (regex.IsMatch(text)) { var match = regex.Match(text); } // if (regex.Match(text) is { Success: true } match)
        @CA2101 [DllImport("shop")] static extern void Open(string name); // CharSet = CharSet.Unicode
        @CA2109 public void OnClick(object sender, EventArgs e) { } // private void OnClick
        @CA2119 public virtual void Open() { } // implements an internal interface: sealed override, or not virtual
        @CA2153 [HandleProcessCorruptedStateExceptions] void Run() { try { } catch (Exception) { } } // let it fail
        @CA2200 catch (IOException ex) { throw ex; } // throw;
        @CA2207 struct Isbn { static int s_size; static Isbn() { s_size = 13; } } // static int s_size = 13;
        @CA2208 throw new ArgumentNullException("The book is missing"); // new ArgumentNullException(nameof(book))
        @CA2211 public static int Count; // private, or a property
        @CA2213 class Shop : IDisposable { Stream _file; public void Dispose() { } } // _file.Dispose();
        @CA2214 public Shop() { Open(); } protected virtual void Open() { } // runs before the derived constructor
        @CA2215 protected override void Dispose(bool disposing) { } // base.Dispose(disposing);
        @CA2216 class Shop : IDisposable { private IntPtr _handle; } // add a finalizer, or use a SafeHandle
        @CA2217 [Flags] enum Genre { Novel = 1, Essay = 2, Poem = 5 } // values must be powers of two: 1, 2, 4
        @CA2218 public override bool Equals(object obj) => ...; // also override GetHashCode
        @CA2219 finally { throw new InvalidOperationException(); } // hides the first exception
        @CA2224 public static bool operator ==(Isbn a, Isbn b) => ...; // also override Equals
        @CA2225 public static Price operator +(Price a, Price b) => ...; // also public static Price Add(Price a, Price b)
        @CA2226 public static bool operator <(Price a, Price b) => ...; // also operator >
        @CA2227 public List<Book> Books { get; set; } // public List<Book> Books { get; }
        @CA2229 [Serializable] class Shop : ISerializable { } // add Shop(SerializationInfo info, StreamingContext context)
        @CA2231 struct Isbn { public override bool Equals(object obj) => ...; } // also == and !=
        @CA2234 client.GetAsync("https://example.com/books") // client.GetAsync(new Uri("https://example.com/books"))
        @CA2235 [Serializable] class Shop { private Stream _file; } // [NonSerialized] private Stream _file;
        @CA2237 class Shop : ISerializable { } // add [Serializable]
        @CA2242 if (price == double.NaN) // always false: double.IsNaN(price)
        @CA2243 [assembly: AssemblyVersion("one")] // "1.0.0.0"
        @CA2244 new Dictionary<int, string> { [1] = "Dune", [1] = "Emma" } // the first value is lost
        @CA2246 book = book.Next = other; // two statements
        @CA2247 new TaskCompletionSource(TaskContinuationOptions.RunContinuationsAsynchronously) // TaskCreationOptions
        @CA2248 format.HasFlag(DayOfWeek.Monday) // a value of format's own enum
        @CA2249 title.IndexOf("Dune") >= 0 // title.Contains("Dune")
        @CA2250 if (token.IsCancellationRequested) throw new OperationCanceledException(); // token.ThrowIfCancellationRequested();
        @CA2251 string.Compare(a, b) == 0 // string.Equals(a, b)
        @CA2252 PreviewApi(); // <EnablePreviewFeatures>true</EnablePreviewFeatures> in the project
        @CA2253 logger.LogInformation("Sold {0}", title); // "Sold {Title}"
        @CA2255 [ModuleInitializer] internal static void Start() { } // only in applications
        @CA2256 [DynamicInterfaceCastableImplementation] interface IShopImpl : IShop { } // implement every member of IShop
        @CA2257 [DynamicInterfaceCastableImplementation] interface IShopImpl : IShop { void Close(); } // static void Close() { }
        @CA2258 <DynamicInterfaceCastableImplementation> Interface IShopImpl ' only C# supports it
        @CA2259 [ThreadStatic] private int _count; // only works on static fields
        @CA2260 struct Isbn : IParsable<int> { } // IParsable<Isbn>
        @CA2261 await taskOfBook.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing); // only with a Task that has no result
        @CA2262 handler.MaxResponseHeadersLength = 65536; // the unit is KB: 64
        @CA2263 Enum.GetValues(typeof(Genre)) // Enum.GetValues<Genre>()
        @CA2264 ArgumentNullException.ThrowIfNull(nameof(book)); // ThrowIfNull(book)
        @CA2265 if (span == null) // if (span.IsEmpty)
        @CA2266 #:package Bookstore@1.0.0 // first line of an app of several files: #!/usr/bin/env dotnet
        @CA2267 #:property Title=My Shop // #:property Title="My Shop"
        @CA2268 [Event(1)] public void Sold() => WriteEvent(2); // WriteEvent(1)
        @CS1591 public class Book { } // add /// <summary>A book of the shop.</summary>
        @CS8600 string title = FindTitle(); // FindTitle returns string?: string? title
        @CS8602 book.Title.Length // Title can be null: book.Title?.Length
        @CS8603 string Find() { return null; } // string? Find()
        @CS8604 Sell(FindBook()); // FindBook returns Book?: check it for null first
        @IL3000 typeof(Shop).Assembly.Location // empty in a single file: AppContext.BaseDirectory
        @IL3001 assembly.GetFile("data.bin") // throws in a single file: an embedded resource
        @IL3002 LoadPlugins(); // it is [RequiresAssemblyFiles]: don't call it in a single-file app
        @IL3003 [RequiresAssemblyFiles] public override void Load() { } // put it on the base method too
        @IL3005 [RequiresAssemblyFiles] static void Main() { } // it has no effect on the entry point
        @RS0005 CodeAction.Create("Fix", Fix) // in a code fix: your own CodeAction class
        @RS0016 public void Sell() { } // add it to PublicAPI.Unshipped.txt
        @XUNIT2013 Assert.Equal(0, books.Count()); // Assert.Empty(books);
        """";

    private const string Security = """"
        @CA2300 new BinaryFormatter().Deserialize(stream) // JsonSerializer.Deserialize<Book>(stream)
        @CA2301 new BinaryFormatter().Deserialize(stream) // no Binder: any type can be created
        @CA2302 formatter.Deserialize(stream) // Binder may be null on some path
        @CA2305 new LosFormatter().Deserialize(text) // JsonSerializer.Deserialize<Book>(text)
        @CA2310 new NetDataContractSerializer().Deserialize(stream) // DataContractSerializer
        @CA2311 new NetDataContractSerializer().Deserialize(stream) // no Binder: any type can be created
        @CA2312 serializer.Deserialize(stream) // Binder may be null on some path
        @CA2315 new ObjectStateFormatter().Deserialize(text) // JsonSerializer.Deserialize<Book>(text)
        @CA2321 new JavaScriptSerializer(new SimpleTypeResolver()).Deserialize<Book>(json) // without the resolver
        @CA2322 serializer.Deserialize<Book>(json) // it may have a SimpleTypeResolver
        @CA2326 settings.TypeNameHandling = TypeNameHandling.All; // TypeNameHandling.None
        @CA2327 new JsonSerializerSettings { TypeNameHandling = TypeNameHandling.Auto } // also needs a SerializationBinder
        @CA2328 JsonConvert.DeserializeObject<Book>(json, settings) // settings may have no SerializationBinder
        @CA2329 new JsonSerializer { TypeNameHandling = TypeNameHandling.Auto }.Deserialize(reader) // set a SerializationBinder
        @CA2330 serializer.Deserialize(reader) // it may have TypeNameHandling and no SerializationBinder
        @CA2350 table.ReadXml(uploaded); // only with files you trust
        @CA2351 dataSet.ReadXml(uploaded); // only with files you trust
        @CA2352 [Serializable] class Order { public DataSet Lines; } // your own classes instead of a DataSet
        @CA2353 [DataContract] class Order { [DataMember] public DataTable Lines; } // List<OrderLine>
        @CA2354 formatter.Deserialize(stream) // Order has a DataSet: a file can run code
        @CA2355 (Order)serializer.Deserialize(stream) // Order has a DataTable: use List<OrderLine>
        @CA2356 [WebMethod] public void Save(DataSet order) { } // your own classes instead of a DataSet
        @CA2361 class OrdersDataSet : DataSet { void Load(XmlReader r) => ReadXml(r); } // only with files you trust
        @CA2362 [Serializable] class OrdersDataSet : DataSet { } // don't deserialize it from untrusted data
        @CA3001 new SqlCommand("SELECT * FROM Books WHERE Title = '" + Request["title"] + "'") // a @title parameter
        @CA3002 Response.Write(Request["title"]); // HttpUtility.HtmlEncode(...)
        @CA3003 File.ReadAllText(Request["file"]) // check that the path stays in your folder
        @CA3004 Response.Write(ex.ToString()); // log it, and show a general message
        @CA3005 searcher.Filter = "(cn=" + Request["name"] + ")"; // escape the name first
        @CA3006 Process.Start(Request["command"]); // pick from a list of known commands
        @CA3007 Response.Redirect(Request["url"]); // only local addresses: Url.IsLocalUrl(url)
        @CA3008 document.SelectNodes("//book[@id='" + Request["id"] + "']") // check the id first
        @CA3009 node.InnerXml = Request["title"]; // node.InnerText
        @CA3010 XamlReader.Parse(Request["xaml"]) // don't load XAML that users send
        @CA3011 Assembly.LoadFrom(Request["plugin"]) // pick from a list of known files
        @CA3012 new Regex(Request["pattern"]) // Regex.Escape(...), and a timeout
        @CA3061 schemas.Add(null, "https://example.com/book.xsd"); // Add(null, XmlReader.Create(...))
        @CA3075 new XmlDocument { XmlResolver = new XmlUrlResolver() } // XmlResolver = null
        @CA3076 transform.Load(path, XsltSettings.TrustedXslt, new XmlUrlResolver()); // XsltSettings.Default
        @CA3077 class ShopXml : XmlDocument { public ShopXml() { } } // set XmlResolver = null in the constructor
        @CA3147 [HttpPost] public ActionResult Sell(int id) // add [ValidateAntiForgeryToken]
        @CA5350 TripleDES.Create() // Aes.Create()
        HMACSHA1.HashData(key, bytes) // HMACSHA256
        @CA5351 MD5.HashData(bytes) // SHA256.HashData(bytes)
        @CA5358 aes.Mode = CipherMode.ECB; // AesGcm, or CBC with a random IV
        @CA5359 handler.ServerCertificateCustomValidationCallback = (_, _, _, _) => true; // remove it
        @CA5360 [OnDeserialized] void Done(StreamingContext c) => File.Delete(_path); // no file or process calls here
        @CA5361 AppContext.SetSwitch("Switch.System.Net.DontEnableSchUseStrongCrypto", true); // false
        @CA5362 [Serializable] class Shelf { public Shelf Next; } // a cycle can make your code loop forever
        @CA5363 [ValidateInput(false)] public ActionResult Save(string title) // remove it
        @CA5364 ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls; // leave it to the system
        @CA5365 runtime.EnableHeaderChecking = false; // true
        @CA5366 dataSet.ReadXml(path); // dataSet.ReadXml(XmlReader.Create(path))
        @CA5367 [Serializable] unsafe class Cover { int* _pixels; } // [NonSerialized] int* _pixels;
        @CA5368 class ShopPage : Page { } // set ViewStateUserKey = Session.SessionID in OnInit
        @CA5369 serializer.Deserialize(stream) // serializer.Deserialize(XmlReader.Create(stream))
        @CA5370 new XmlValidatingReader(stream, XmlNodeType.Document, null) // XmlReader.Create(stream, settings)
        @CA5371 XmlSchema.Read(stream, null) // XmlSchema.Read(XmlReader.Create(stream), null)
        @CA5372 new XPathDocument(path) // new XPathDocument(XmlReader.Create(path))
        @CA5373 new PasswordDeriveBytes(password, salt) // Rfc2898DeriveBytes.Pbkdf2(...)
        @CA5374 new XslTransform() // new XslCompiledTransform()
        @CA5375 account.GetSharedAccessSignature(policy) // a service SAS, for one container
        @CA5376 file.GetSharedAccessSignature(policy, null, null, SharedAccessProtocol.HttpsOrHttp, null) // HttpsOnly
        @CA5377 blob.GetSharedAccessSignature(policy) // with a stored access policy, which can be revoked
        @CA5378 AppContext.SetSwitch("Switch.System.ServiceModel.DisableUsingServicePointManagerSecurityProtocols", true); // false
        @CA5379 new Rfc2898DeriveBytes(password, salt, 600000, HashAlgorithmName.SHA1) // HashAlgorithmName.SHA256
        @CA5380 new X509Store(StoreName.Root).Add(certificate); // StoreName.My
        @CA5381 store.Add(certificate); // store may be StoreName.Root
        @CA5382 Response.Cookies.Append("cart", id); // new CookieOptions { Secure = true }
        @CA5383 Response.Cookies.Append("cart", id, options); // options.Secure may be false
        @CA5384 DSA.Create() // RSA.Create(2048) or ECDsa.Create()
        @CA5385 RSA.Create(1024) // RSA.Create(2048)
        @CA5386 ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12; // leave it to the system
        @CA5387 new Rfc2898DeriveBytes(password, salt, 1000) // 100000 iterations or more
        @CA5388 new Rfc2898DeriveBytes(password, salt, count) // count may be under 100000
        @CA5389 entry.ExtractToFile(Path.Combine(folder, entry.FullName)); // check the full path stays in folder
        @CA5390 aes.Key = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16]; // read it from a secret store
        @CA5391 [HttpPost] public IActionResult Sell(int id) // add [ValidateAntiForgeryToken]
        @CA5392 [DllImport("shop.dll")] static extern void Open(); // [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        @CA5393 [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)] // DllImportSearchPath.System32
        @CA5394 new Random().Next() // RandomNumberGenerator.GetInt32(100), for tokens and passwords
        @CA5395 public IActionResult Sell(int id) // add [HttpPost], or another verb
        @CA5396 new HttpCookie("cart") // { HttpOnly = true }
        @CA5397 stream.AuthenticateAsClient(host, null, SslProtocols.Tls11, true); // SslProtocols.None: the system picks
        @CA5398 stream.AuthenticateAsClient(host, null, SslProtocols.Tls12, true); // SslProtocols.None: the system picks
        @CA5399 new HttpClient(new HttpClientHandler()) // CheckCertificateRevocationList = true
        @CA5400 new HttpClient(handler) // handler.CheckCertificateRevocationList may be false
        @CA5401 aes.CreateEncryptor(key, iv) // aes.CreateEncryptor(): a new random IV each time
        @CA5402 aes.CreateEncryptor() // aes.IV may have been set to a fixed value
        @CA5403 new X509Certificate2(new byte[] { 1, 2, 3 }) // load it from a file or a store
        @CA5404 new TokenValidationParameters { ValidateLifetime = false } // true
        @CA5405 parameters.AudienceValidator = (_, _, _) => true; // check the audience
        """";

    private const string CodeStyle = """"
        @IDE0001 System.Console.WriteLine(title); // Console.WriteLine(title);
        @IDE0002 Shop.Close(); // inside Shop: Close();
        @IDE0010 switch (genre) { case Genre.Novel: break; } // add case Genre.Essay and default
        @IDE0035 return; Close(); // Close() never runs: remove it
        @IDE0043 string.Format("{0} {1}", title) // two placeholders, one argument
        @IDE0050 new { Title = "Dune", Pages = 412 } // (Title: "Dune", Pages: 412)
        @IDE0051 private void OldSell() { } // nothing calls it: remove it
        @IDE0052 private int _count; void Sell() => _count = 1; // written, never read
        @IDE0055 if(inStock){Sell( book );} // if (inStock) { Sell(book); }
        @IDE0064 struct Isbn { readonly int _id; void Reset() => this = default; } // changes a readonly field: int _id;
        @IDE0072 genre switch { Genre.Novel => 1 } // add Genre.Essay => 2, _ => 0
        @IDE0076 [assembly: SuppressMessage("Design", "CA1000", Scope = "member", Target = "~M:Gone")] // no such member
        @IDE0077 [assembly: SuppressMessage(..., Target = "Bookstore.Shop.#Sell()")] // Target = "~M:Bookstore.Shop.Sell"
        @IDE0079 #pragma warning disable CS0168 // nothing in the file gives CS0168: remove it
        @IDE0080 if (book! is Novel) // if (book is Novel)
        @IDE0081 Sub Sell(ByVal book As Book) ' Sub Sell(book As Book)
        @IDE0082 typeof(Book).Name // nameof(Book)
        @IDE0110 book is Novel _ // book is Novel
        @IDE0120 books.Where(b => b.InStock).Any() // books.Any(b => b.InStock)
        @IDE0121 books.Where(b => b is Novel).Cast<Novel>() // books.OfType<Novel>()
        @IDE0240 #nullable enable // a second one in the file: remove it
        @IDE0241 #nullable enable // over an enum, where nothing can be null: remove it
        @IDE0280 [return: NotNullIfNotNull("title")] // nameof(title)
        @IDE0370 var title = "Dune"!; // var title = "Dune";
        @IDE0380 unsafe void Sell() { Close(); } // no pointers: void Sell()
        @IDE0390 async Task SellAsync() { Close(); } // no await: void Sell()
        @IDE0391 async Task<int> CountAsync() => 1; // no await: Task.FromResult(1), without async
        @IDE1006 private int Count; // private int _count; with the naming rules of the file
        @IDE1007 Sel(book); // no method has this name: Sell(book)
        @IDE3000 throw new NotImplementedException(); // Visual Studio offers to write it with Copilot
        """";

    private const string StyleCop = """"
        @SA0001 <GenerateDocumentationFile>true</GenerateDocumentationFile> // missing in the project
        @SA0002 stylecop.json: { "settings": { "indentation": } } // not valid JSON
        @SA1000 if(inStock) // if (inStock)
        @SA1001 Sell(book , 2) // Sell(book, 2)
        @SA1002 for (var i = 0;i < 3 ;i++) // for (var i = 0; i < 3; i++)
        @SA1003 var total=price+vat; // var total = price + vat;
        @SA1004 ///<summary>A book.</summary> // /// <summary>A book.</summary>
        @SA1005 //sold out // // sold out
        @SA1006 # region Books // #region Books
        @SA1007 operator+(Price a, Price b) // operator +(Price a, Price b)
        @SA1008 Sell (book) // Sell(book)
        @SA1009 Sell(book ) // Sell(book)
        @SA1010 books [0] // books[0]
        @SA1011 books[0 ] // books[0]
        @SA1012 new Book {Title = "Dune" } // new Book { Title = "Dune" }
        @SA1013 new Book { Title = "Dune"} // new Book { Title = "Dune" }
        @SA1014 List <Book> // List<Book>
        @SA1015 List<Book > // List<Book>
        @SA1016 [ Obsolete] // [Obsolete]
        @SA1017 [Obsolete ] // [Obsolete]
        @SA1018 int ? pages // int? pages
        @SA1019 book . Title // book.Title
        @SA1020 count ++ // count++
        @SA1021 var change = - 1; // var change = -1;
        @SA1022 var change = + 1; // var change = +1;
        @SA1023 int * pointer = & value; // int* pointer = &value;
        @SA1024 class Novel:Book // class Novel : Book
        @SA1025 var title  = "Dune"; // var title = "Dune";
        @SA1026 new [] { 1, 2 } // new[] { 1, 2 }
        @SA1027 →   Sell(book); // ····Sell(book);
        @SA1028 Sell(book);···· // Sell(book);
        @SA1100 base.Sell(); // this.Sell(), when this class doesn't override Sell
        @SA1101 Sell(book); // this.Sell(book);
        @SA1102 from b in books

        where b.InStock // no blank line between clauses
        @SA1103 from b in books where b.InStock
        select b // all on one line, or one line each
        @SA1104 from b in books where b.Match(
            title) select b // select goes on a new line after a clause of several lines
        @SA1105 from b in books select b.With(
            title) // a clause of several lines starts on its own line
        @SA1106 Sell(book);; // Sell(book);
        @SA1107 Sell(book); Close(); // one line each
        @SA1108 if (inStock) // enough copies
        { // the comment goes above the if, or inside the braces
        @SA1109 if (inStock)
        #region Sell
        { // the region goes inside the braces, or around the if
        @SA1110 Sell
            (book); // Sell(book);
        @SA1111 Sell(book
            ); // Sell(book);
        @SA1112 Close(
            ); // Close();
        @SA1113 Sell(book
            , 2); // the comma goes after book
        @SA1114 Sell(

            book); // no blank line before the parameters
        @SA1115 Sell(
            book,

            2); // no blank line between parameters
        @SA1116 Sell(book,
            2); // Sell( and then each argument on its own line
        @SA1117 Sell(book, 2,
            today); // all on one line, or one line each
        @SA1118 Sell(book, 2 +
            extra); // var copies = 2 + extra; Sell(book, copies);
        @SA1119 var total = (price); // var total = price;
        @SA1120 // // an empty comment: write something, or remove it
        @SA1121 String title; // string title;
        @SA1122 var title = ""; // var title = string.Empty;
        @SA1123 void Sell() { #region Ship ... #endregion } // no regions inside a method
        @SA1124 #region Books // no regions: split the class
        @SA1125 Nullable<int> pages; // int? pages;
        @SA1126 Sell(); // this.Sell(), base.Sell() or Shop.Sell() (the rule isn't implemented)
        @SA1127 class Shelf<T> where T : Book // where goes on its own line
        @SA1128 public Shop() : base() // : base() goes on its own line
        @SA1129 var isbn = new Isbn(); // default(Isbn), for a struct
        @SA1130 delegate (Book b) { Sell(b); } // b => Sell(b)
        @SA1131 if (10 < pages) // if (pages > 10)
        @SA1132 private int _pages, _copies; // one declaration each
        @SA1133 [Obsolete, Serializable] // [Obsolete] and [Serializable], each in its own brackets
        @SA1134 [Obsolete] public void Sell() // the attribute goes on its own line
        @SA1135 namespace Bookstore { using Books; } // using Bookstore.Books;
        @SA1136 enum Genre { Novel, Essay } // one value per line
        @SA1137 void Sell()
        {
            Ship(book);
          Close(); // same indentation as Ship
        @SA1139 var pages = (long)1; // 1L
        @SA1141 ValueTuple<string, int> book; // (string Title, int Pages) book;
        @SA1142 book.Item1 // book.Title, when the tuple has names
        @SA1143 var price = inStock ? full
            : reduced; // all on one line, or ? and : each on its own line
        @SA1144 var title = "Du[U+200B]ne"; // a zero-width character nobody sees: write \u200B
        @SA1145 if (sold = Sell(book)) // sold = Sell(book); if (sold)
        @SA1200 using System;
        namespace Bookstore { } // the using goes inside the namespace (or outside: stylecop.json)
        @SA1201 public void Sell() { } private int _pages; // fields, constructors, properties, then methods
        @SA1202 private void Ship() { } public void Sell() { } // public first
        @SA1203 private int _pages; private const int Max = 10; // constants first
        @SA1204 public void Sell() { } public static void Open() { } // static first
        @SA1205 partial class Shop { } // public partial class Shop
        @SA1206 static public void Open() // public static void Open()
        @SA1207 internal protected void Open() // protected internal void Open()
        @SA1208 using Bookstore; using System; // using System; first
        @SA1209 using Shop = Bookstore.Shop; using System; // aliases last
        @SA1210 using System.Text; using System.IO; // System.IO, then System.Text
        @SA1211 using Shop = Bookstore.Shop; using Book = Bookstore.Book; // Book, then Shop
        @SA1212 int Pages { set { } get { } } // get, then set
        @SA1213 event EventHandler Sold { remove { } add { } } // add, then remove
        @SA1214 private int _pages; private readonly int _max; // readonly first
        @SA1215 private int _pages; private readonly int _max; // readonly first (now part of SA1214)
        @SA1216 using static System.Math; using System; // using static after the others
        @SA1217 using static System.Math; using static System.Console; // Console, then Math
        @SA1300 class book { } // class Book { }
        @SA1301 public void Sell() { } // for names that must start in lower case (the rule isn't used)
        @SA1302 interface Store { } // interface IStore
        @SA1303 private const int max = 10; // Max
        @SA1304 internal readonly int max; // Max
        @SA1305 var strTitle = "Dune"; // title
        @SA1306 private int Pages; // pages
        @SA1307 public int pages; // Pages
        @SA1308 private int m_pages; // pages
        @SA1309 private int _pages; // pages
        @SA1310 private int max_pages; // maxPages
        @SA1311 private static readonly int max = 10; // Max
        @SA1312 var Title = "Dune"; // title
        @SA1313 void Sell(Book Book) // book
        @SA1314 class Shelf<Item> // class Shelf<TItem>
        @SA1315 override void Sell(Book b) // Sell(Book book), as in the base class
        @SA1316 (string title, int pages) // (string Title, int Pages)
        @SA1317 var título = "Dune"; // title
        @SA1400 class Book { } // internal class Book { }
        @SA1401 public int Pages; // public int Pages { get; set; }
        @SA1402 class Book { } class Shelf { } // one file each
        @SA1403 namespace Books { } namespace Shelves { } // one file each
        @SA1404 [SuppressMessage("Design", "CA1000")] // Justification = "..."
        @SA1405 Debug.Assert(pages > 0); // Debug.Assert(pages > 0, "A book has pages.");
        @SA1406 Debug.Fail(""); // Debug.Fail("The shelf is missing.");
        @SA1407 a + b * c // a + (b * c)
        @SA1408 a || b && c // a || (b && c)
        @SA1409 try { } finally { } // code that does nothing: remove it
        @SA1410 delegate () { Close(); } // delegate { Close(); }
        @SA1411 [Obsolete()] // [Obsolete]
        @SA1412 Book.cs saved as ANSI // save it as UTF-8 with a BOM
        @SA1413 new[]
        {
            "Dune",
            "Emma" // "Emma",
        }
        @SA1414 (string, int) Find() // (string Title, int Pages) Find()
        @SA1415 internal class Shop { public void Open() { } } // internal void Open()
        @SA1500 if (inStock) {
            Sell(book); // the { goes on its own line
        }
        @SA1501 if (inStock) { Sell(book); } // the braces and the call on their own lines
        @SA1502 class Shop { public int Pages; } // the braces and the members on their own lines
        @SA1503 if (inStock)
            Sell(book); // { Sell(book); }
        @SA1504 int Pages
        {
            get { return _pages; }
            set
            {
                _pages = value;
            } // both accessors on one line, or both on several
        }
        @SA1505 {

            Sell(book); // no blank line after {
        @SA1506 /// <summary>Sells a book.</summary>

        public void Sell() // no blank line after the comment
        @SA1507 Sell(book);


        Close(); // one blank line at most
        @SA1508     Sell(book);

        } // no blank line before }
        @SA1509 if (inStock)

        { // no blank line before {
        @SA1510 }

        else // no blank line before else, catch and finally
        @SA1511 do { ... }

        while (more); // no blank line before while
        @SA1512 // Ship it

        Ship(book); // no blank line after the comment
        @SA1513 }
        Close(); // a blank line after }
        @SA1514 public int Pages { get; }
        /// <summary>The title.</summary> // a blank line before it
        @SA1515 Sell(book);
        // Ship it // a blank line before it
        @SA1516 public void Sell() { ... }
        public void Ship() { ... } // a blank line between them
        @SA1517 (blank line)
        using System; // the file starts with code
        @SA1518 }
        (blank lines) // the file ends right after the last }, or with one line break
        @SA1519 if (inStock)
            Sell(
                book); // braces around a call of several lines
        @SA1520 if (inStock) { Sell(book); }
        else Close(); // braces in both, or in none
        @SA1521 [Obsolete]

        public void Sell() // no blank line after the attribute
        @SA1600 public class Book { } // add /// <summary>A book of the shop.</summary>
        @SA1601 public partial class Shop { } // add /// <summary>...</summary>
        @SA1602 enum Genre { Novel } // add /// <summary>...</summary> over Novel
        @SA1603 /// <summary>A book. // close it: </summary>
        @SA1604 /// <param name="book">The book.</param> // add a <summary>
        @SA1605 /// <remarks>...</remarks> over a partial class // add a <summary> or <content>
        @SA1606 /// <summary></summary> // write what it is
        @SA1607 /// <summary></summary> over a partial class // write what it is
        @SA1608 /// <summary>Summary description for Shop.</summary> // write your own
        @SA1609 /// <summary>Gets the pages.</summary> // also <value>The number of pages.</value>
        @SA1610 /// <value></value> // <value>The number of pages.</value>
        @SA1611 void Sell(Book book) // add /// <param name="book">The book to sell.</param>
        @SA1612 /// <param name="item">...</param> over Sell(Book book) // name="book"
        @SA1613 /// <param>The book.</param> // <param name="book">
        @SA1614 /// <param name="book"></param> // write what it is
        @SA1615 int Count() // add /// <returns>The number of books.</returns>
        @SA1616 /// <returns></returns> // write what it returns
        @SA1617 /// <returns>Nothing.</returns> over void Sell() // remove it
        @SA1618 class Shelf<TItem> // add /// <typeparam name="TItem">What it holds.</typeparam>
        @SA1619 partial class Shelf<TItem> // add /// <typeparam name="TItem">What it holds.</typeparam>
        @SA1620 /// <typeparam name="T">...</typeparam> over Shelf<TItem> // name="TItem"
        @SA1621 /// <typeparam>...</typeparam> // <typeparam name="TItem">
        @SA1622 /// <typeparam name="TItem"></typeparam> // write what it is
        @SA1623 /// <summary>The pages.</summary> // <summary>Gets or sets the pages.</summary>
        @SA1624 /// <summary>Gets or sets the pages.</summary> over int Pages { get; private set; } // Gets the pages.
        @SA1625 /// <summary>The book.</summary>
        /// <param name="book">The book.</param> // two texts that say different things
        @SA1626 /// ship it, inside a method // // ship it
        @SA1627 /// <remarks></remarks> // write it, or remove it
        @SA1628 /// <summary>a book.</summary> // A book.
        @SA1629 /// <summary>A book</summary> // A book.
        @SA1630 /// <summary>Book</summary> // more than one word
        @SA1631 /// <summary>-----</summary> // words, not symbols
        @SA1632 /// <summary>A b.</summary> // a longer text
        @SA1633 using System; // <copyright file="Book.cs" company="Bookstore">...</copyright> above it
        @SA1634 // Books of the shop. // the header needs a <copyright> tag
        @SA1635 // <copyright file="Book.cs" company="Bookstore"></copyright> // the text is missing
        @SA1636 // Copyright (c) Someone else // the copyrightText of stylecop.json
        @SA1637 // <copyright company="Bookstore"> // file="Book.cs"
        @SA1638 // <copyright file="Shop.cs"> in Book.cs // file="Book.cs"
        @SA1639 // <copyright ...>...</copyright> // also <summary>What the file holds.</summary>
        @SA1640 // <copyright file="Book.cs" company=""> // company="Bookstore"
        @SA1641 // <copyright file="Book.cs" company="Other"> // the companyName of stylecop.json
        @SA1642 /// <summary>Creates a shop.</summary> over a constructor // Initializes a new instance of the <see cref="Shop"/> class.
        @SA1643 /// <summary>Destroys it.</summary> over ~Shop() // Finalizes an instance of the <see cref="Shop"/> class.
        @SA1644 /// <summary>A book.
        ///
        /// Of the shop.</summary> // no blank lines in it
        @SA1645 /// <include file="gone.xml" path="docs/book"/> // a file that exists
        @SA1646 /// <include file="docs.xml" path="docs/gone"/> // a path that exists in the file
        @SA1647 /// <include file="docs.xml"/> // file and path
        @SA1648 /// <inheritdoc/> over a class with no base class // write the <summary>
        @SA1649 class Shop { } in Book.cs // Shop.cs
        @SA1650 /// <summary>A bok.</summary> // A book.
        @SA1651 /// <placeholder>A book.</placeholder> // check the text and remove the tag
        @SA1652 <GenerateDocumentationFile>true</GenerateDocumentationFile> // missing in the project
        @SA1653 /// <summary>...</summary> over two parts of partial class Shop // <content> in the second
        @SA1654 /// <see cref="List<Book>"/> // cref="List{Book}"
        @SA1655 /// <summary>A book.
        /// </summary> // both tags on the text's line, or each on its own line
        """";

    private const string Options = """"
        @tab_width class Book
        {
        →   public string Title { get; set; } // → takes this many columns
        }
        @end_of_line Sell(book);⏎ // ⏎ is LF, CR LF or CR
        @charset // Prémio Camões: é and õ are kept in the file with this encoding
        @dotnet_remove_unnecessary_suppression_exclusions #pragma warning disable CS0168 // kept, though nothing needs it
        [*.cs]
        dotnet_remove_unnecessary_suppression_exclusions = CS0168
        @visual_basic_preferred_modifier_order Private Shared ReadOnly s_books As List(Of Book) ' not Shared Private ReadOnly
        @visual_basic_style_unused_value_assignment_preference Dim unused = Sell(book) ' the value is never read
        @visual_basic_style_unused_value_expression_statement_preference Dim unused = Sell(book) ' instead of Sell(book)
        @dotnet_member_insertion_location class Shop
        {
            private int _pages;
            private int _copies; // with_other_members_of_the_same_kind

            public void Sell() { }

            private int _copies; // at_the_end
        }
        @dotnet_analyzer_diagnostic.severity [*.cs]
        dotnet_analyzer_diagnostic.severity = warning
        # a rule with its own line keeps it
        dotnet_diagnostic.CA1822.severity = none
        @api_surface [*.cs]
        dotnet_code_quality.CA1062.api_surface = public

        public void Sell(Book book) { }   // checked
        internal void Ship(Book book) { } // not checked
        @excluded_symbol_names public void Validate(Book book) { } // not checked, with excluded_symbol_names = Validate
        @excluded_type_names_with_derived_types class OrdersController : BaseController { } // not checked: BaseController is in the list
        @null_check_validation_methods Guard.NotNull(book);
        Ship(book.Id); // CA1062 knows book was checked
        @output_kind [*.cs]
        dotnet_code_quality.CA2007.output_kind = DynamicallyLinkedLibrary

        await LoadAsync(); // CA2007 in a library, nothing in an application
        @dispose_analysis_kind var stream = File.OpenRead(path);
        Read(stream);     // if this throws, stream isn't disposed: only the AllPaths kinds report it
        stream.Dispose();
        @exclude_async_void_methods async void OnClick() { await LoadAsync(); } // true: CA2007 doesn't ask for ConfigureAwait
        @exclude_single_letter_type_parameters class Shelf<S> { } // true: CA1715 doesn't ask for TS
        @required_modifiers private static readonly int s_max = 10; // CA1802: const
        private readonly int _max = 10;         // not checked with required_modifiers = static
        @additional_string_formatting_methods Text.Format("{0} {1}", title); // CA2241: one argument is missing
        @disallowed_symbol_names try { Sell(book); } catch (Exception) { } // CA1031 only looks where these are used
        @exclude_ordefault_methods books.FirstOrDefault() // true: CA1826 accepts it on a list
        @ignore_internalsvisibleto [assembly: InternalsVisibleTo("Bookstore.Tests")]
        internal class Shop { } // true: CA1812 and CA1852 report it anyway
        @try_determine_additional_string_formatting_methods_automatically void Log(string format, params object[] args) { }
        Log("{0} {1}", title); // true: CA2241 treats Log like string.Format
        @unsafe_DllImportSearchPath_bits [DefaultDllImportSearchPaths(DllImportSearchPath.UserDirectories)] // CA5393, if its number is in the value
        @exclude_aspnet_core_mvc_controllerbase [HttpPost] public IActionResult Sell(int id) // true: CA5391 skips classes of ControllerBase
        @enum_values_prefix_trigger enum Genre { GenreNovel, Essay } // AnyEnumValue: one value is enough for CA1712
        @exclude_indirect_base_types class Books : BookList { } // true: CA1710 doesn't look at what BookList derives from
        @additional_required_suffixes class Corner : IShelf { } // CA1710: CornerShelf
        @additional_required_generic_interfaces class Corner : IShelf { } // CA1010: also implement IEnumerable<T>
        @additional_inheritance_excluded_symbol_names class Orders : GeneratedOrders { } // CA1501 doesn't count these base classes
        @analyzed_symbol_kinds namespace Bookstore.Error; // CA1716 checks only the kinds in the list
        @use_naming_heuristic void Show(string message) { }
        Show("Sold out"); // true: CA1303 reports it, for the name message
        @additional_use_results_methods shop.TryOpen(); // CA1806: its result is ignored
        @allowed_suffixes class BookEx { } // CA1711 accepts Ex when it is in the list
        @exclude_structs struct Point { public int X; } // true: CA1051 accepts it
        @additional_enum_none_names enum Genre { Unknown = 0, Novel = 1 } // CA1008 accepts Unknown for zero
        @enumeration_methods Books.Enumerate(query);
        foreach (var book in query) { } // CA1851: the second time query runs
        @linq_chain_methods var sorted = Books.Sorted(query); // doesn't run query yet, so CA1851 doesn't count it
        @assume_method_enumerates_parameters Show(query);
        Show(query); // true: CA1851 counts each call as one more run
        @interprocedural_analysis_kind void Sell(Book book) { Check(book); Ship(book.Id); }
        void Check(Book book) { ArgumentNullException.ThrowIfNull(book); } // None: the rule doesn't look inside Check
        @max_interprocedural_method_call_chain A(book); // A calls B, B calls C: 3 follows them all, 2 stops at B
        @max_interprocedural_lambda_or_local_function_call_chain books.ForEach(b => Check(b)); // how many lambdas deep the rule follows
        @points_to_analysis_kind _book = new Book();
        Ship(_book.Id); // Complete follows fields and properties too; it takes longer
        @copy_analysis var other = book;
        ArgumentNullException.ThrowIfNull(other);
        Ship(book.Id); // true: the rule knows book and other are the same
        @sufficient_IterationCount_for_weak_KDF_algorithm new Rfc2898DeriveBytes(password, salt, 50000) // CA5387: under the number set here
        """";
}

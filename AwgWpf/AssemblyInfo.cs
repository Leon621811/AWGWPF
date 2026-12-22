using System.Windows;
using System.Runtime.CompilerServices;

// 允许测试项目访问 internal 成员（如 FileLog、IniDocument 的内部构造），便于单元测试。
[assembly: InternalsVisibleTo("AwgWpf.Tests")]

// WPF 主题资源查找策略：不在外部程序集找主题字典，通用字典从本程序集加载。
[assembly:ThemeInfo(
    ResourceDictionaryLocation.None,            //where theme specific resource dictionaries are located
                                                //(used if a resource is not found in the page,
                                                // or application resource dictionaries)
    ResourceDictionaryLocation.SourceAssembly   //where the generic resource dictionary is located
                                                //(used if a resource is not found in the page,
                                                // app, or any theme specific resource dictionaries)
)]

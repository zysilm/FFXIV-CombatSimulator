namespace CombatSimulator;

/// <summary>What Configuration.EnemyControl.cs needs of the rest of the plugin's configuration.</summary>
public partial class Configuration
{
    [Newtonsoft.Json.JsonExtensionData]
    public IDictionary<string, Newtonsoft.Json.Linq.JToken>? PrivateConfigFields { get; set; }
    [Newtonsoft.Json.JsonIgnore] public int Saves { get; private set; }
    public void Save() => Saves++;
}

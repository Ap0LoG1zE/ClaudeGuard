using System.Collections.Generic;
public class MockFirewall {
    public Dictionary<int,bool> FirewallEnabled = new Dictionary<int,bool>{{1,true},{2,true},{4,true}};
    public int LocalPolicyModifyState;
    public MockFirewall Rules { get { return this; } }
    public MockFirewall Item(string key) { return key == "test" ? this : null; }
    public bool Enabled = true;
    public int Direction=2, Action=0, Protocol=256, Profiles=int.MaxValue;
    public string ApplicationName=@"C:\GuardTest\Claude.exe", LocalPorts="", RemotePorts="", LocalAddresses="*", RemoteAddresses="*", ServiceName="", InterfaceTypes="All";
    public object Interfaces = null;
}

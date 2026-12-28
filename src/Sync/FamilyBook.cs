using System.Collections.Generic;

namespace FamilyTimeMP
{
    /// <summary>How <see cref="PupLedger"/> writes the owners of pups into a save. Needs no running game.</summary>
    internal static class FamilyBook
    {
        private const byte Format = 1;

        internal struct Pup
        {
            public ushort Handle;
            public bool Locked;     // by its owner
        }

        internal static byte[] Write(Dictionary<string, List<Pup>> families)
        {
            ByteWriter writer = new ByteWriter().Byte(Format).UShort((ushort)(families == null ? 0 : families.Count));
            if (families == null) return writer.ToArray();
            foreach (KeyValuePair<string, List<Pup>> family in families)
            {
                writer.String(family.Key).UShort((ushort)family.Value.Count);
                for (int i = 0; i < family.Value.Count; i++) writer.UShort(family.Value[i].Handle).Bool(family.Value[i].Locked);
            }
            return writer.ToArray();
        }

        internal static Dictionary<string, List<Pup>> Read(byte[] data)
        {
            ByteReader reader = new ByteReader(data);
            Dictionary<string, List<Pup>> families = new Dictionary<string, List<Pup>>();
            if (reader.Byte() != Format) return families;
            int count = reader.UShort();
            for (int f = 0; f < count; f++)
            {
                string key = reader.String();
                int pups = reader.UShort();
                List<Pup> list = new List<Pup>();
                for (int i = 0; i < pups; i++) list.Add(new Pup { Handle = reader.UShort(), Locked = reader.Bool() });
                if (key.Length > 0) families[key] = list;
            }
            return families;
        }
    }
}

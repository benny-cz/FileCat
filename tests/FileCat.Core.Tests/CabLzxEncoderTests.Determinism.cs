using System.Security.Cryptography;
using System.Text.Json;
using FileCat.Archives.Writing;
using FileCat.Core.Archives.Cab;
using FileCat.Tests;

namespace FileCat.Core.Tests;

public sealed partial class CabLzxEncoderTests
{
    // SHA-256 of the concatenated CFDATA payloads. The first table is from
    // the FileCat-owned I1–I7 inputs; the second is from the six pinned corpus
    // cabinets in the exact-source Windows benchmark at eeb246fc3.
    private static readonly string[] BuiltinPayloadPins =
    [
        "w15-l2: c233adbab6da037dded19eeadaea1dd151d8ed77361e3c1b381944fde5342af4 e6df702ac4e9b58067e72aa78ca140130e70940a653161edae775911d667cdbd 3a8028fd40dc4f0312a95c057864b58693292fb13110d567938086e60cb15476 569576de872651f4456da037bfbacc81d00d1f1ca3ba278cb09ffbf80bdf8533 d74b4e85d6a3e9182b64106265a5e56efd6b6c6d184d16e443660f35015d8b9a d9ea1c508c4695cbe4a073f0d7effc36a8782bb6c9b3ce3d9773f6812925ec2e da0955738aa929b82c39ece166775ecf7e978baa7188851056c3287675a7de82",
        "w15-l3: 9263747d94436f385bfda05eb4f2a1c883f4465cc85dbbaf3af9549e2b0c5e9c 78960c4bb033860b998de3197b0cbfab685beaab61f527f49a4d46ff7b017935 afd8cafd531b4e121948b38dd5da039f2f4f426b5ea13e8ec0a32a0f5211142a 569576de872651f4456da037bfbacc81d00d1f1ca3ba278cb09ffbf80bdf8533 e78e7101f80c467259627114be5676121f9a460ed18769473126b6acec12060b 3008c73b83fd058648faa177e3c8dc2816c8d8099d78fd8452078e7b3d81a71d 1da81920904c5d68937c850445ce5d3a9f6e5bee8b5ee754b9512a84e2e56ec7",
        "w16-l2: e5b362d38be7a7b11d331e2f35039a7c4ce0f7224b63d670a431fc8904043d79 70a6efb21093973a3c34b562d77deeef32ec62b451ed4b65f8f96d5121b8e444 5f1d128bd32fa41246c6efc7776dbcbe3581b31cbb5ae0c2518322ae0d6822d1 ee39fde53503c0823b2e00071e83a40d09d5a80be4d59085e90613cb6f1f283c 3271dd86895195d5ea3ace235a68b42e549bc5c532c18acdb27a0e0e088900d6 05c49425f087004645682654b1b401d62f7c1656d8dd9bfa971bbf757b3bff69 f7946fe2881093a8946808084f0f3c71cd89a5634e6b1a1f070984bf50993d60",
        "w16-l3: 9f709ff6bab4963f5f3b62676e3a80f9287b38e9e0b018f554f164a80488df9a e3654df24eda7a7c1d527d1d1f7144ee276f6a7789412dc401971f9e27124ac9 31fbc825bc60408b8bf1acc6e1f0e5b10de266ed2df4da45ddf76fb09c55ad6c ee39fde53503c0823b2e00071e83a40d09d5a80be4d59085e90613cb6f1f283c 4c218630a2d3d558867c9ca13fff4547f0c8137affd3d7afb9acdddce84b594a 96a5eec48f9bf752920f3857c9c7cd346ddf98b05f2394d93004a4f1952dc621 40d5c5e112a79aa6b3a012ae3bde9f0e8c0cd1d4763c7c80b535a54e2753eaf1",
        "w17-l2: 1eb6496b01c9b002a584e3d175a42de791e190d33641ded1219181d218222e7a 20a415ea8fe4180f196cc9f5f46f37685c3055d4e31d963dcf7fefe906cc509c 5f1d128bd32fa41246c6efc7776dbcbe3581b31cbb5ae0c2518322ae0d6822d1 4aa6ed9faf0c93d298eda6a6143e541935c8c8f81a63b7cf654c7edab12836ac 3b0d84db4ce3ebcc4ad38c2808b3c2ff301d71bd39b714bf6672ca97c2b0758a 4a23e190559c2493e670d9564515932da6c2c6baf6902fa70cfc2b3f44781bc4 7bbaca5aa3324f2c5aece1dfcf9605019ffde4e8e6762bbcce0bd6f35eef5328",
        "w17-l3: ce22ac10795d2a549206d2ba26c281618522c9b04a4f6ddd00c1dce2466d7eb3 b5bd2a636783dc85a6bfe31e53e08856584ec7cb6afeaeb7877f24e5794b84e6 31fbc825bc60408b8bf1acc6e1f0e5b10de266ed2df4da45ddf76fb09c55ad6c 4aa6ed9faf0c93d298eda6a6143e541935c8c8f81a63b7cf654c7edab12836ac 9d83541d154634f09b47eb788576f060e2c330c330024528872e752b50bf502d afed48167c9b532e67e5b9f2a074e2a1faf650b7f087bf65dffcc819cc487852 56ec7438fe41584c8056bb0b16ef7fc204f5af33db9c423ff51d25e3fc2d6c7b",
        "w18-l2: e33f6a4e780b63060a5aba904fbae4350ec8fa19e8482ba8594aad75a2279050 2a978a73f65f2cec7163d934cc8873aae8c05bcc80df2190feafee5e0a1cf03d 5f1d128bd32fa41246c6efc7776dbcbe3581b31cbb5ae0c2518322ae0d6822d1 bae06ccbae8fd3232dd79f5e176c304c68f85ec3fc57dfad0a34a91b3ecc11dc b071fab8556b5a2ba039d73108c200f4ba4c3d8d494e064327de553694d6dd1c 3698b800f33eddd3ea50eff4e4b4d6ebbdb388c611bb32a57b895514408a3a70 da813f256368d84e959f2b7c704cf7010ff54fc022776f6aeff77de12ee75357",
        "w18-l3: a651bb7f2f306d27dee6a9c38bc5a1e30fa307cc5ce22dfe1e41a0cc58439b02 7e6d6ded161b1f8ab681f610270f3a140cf97dbc3bd68646c1c6b248247443fa 31fbc825bc60408b8bf1acc6e1f0e5b10de266ed2df4da45ddf76fb09c55ad6c bae06ccbae8fd3232dd79f5e176c304c68f85ec3fc57dfad0a34a91b3ecc11dc 85c2dd206e99b11f3d8673bef4237c00c5994bee12195a30bf91c11957b7ed34 4bd4cfbc1d36e4332de771ebcf7bbdcaf2cc9afe40a25aec7ef6dcc1521ff60c 0a3c04f55da7c78a646f8bea37c41ab4bce04c4068a0d97b0bda990e20ca6f9b",
        "w19-l2: 8bc790701a9a72dce13884834cbfe8f5f65b87d5fa9a43ab58542a567b6e79ea 8076dc648d697dd5dd46b5be94da58e463145e8c9f8845e7e8391cde8bc6fe2d 5f1d128bd32fa41246c6efc7776dbcbe3581b31cbb5ae0c2518322ae0d6822d1 b0bf1fe695f501f9ef7b21dd8516ea74699436a4be2d3c9b4b4eadce1ed87db2 82eb022b84f8fcd575d678c2af3dca81be46a561eda3211d2aadf188aa5ea1cd 8855fc82b601d16848c337d75027c43ea46a0489cc7a669a95625b3bad09340b 9fb29a168c03bf0b3c426cbbde98097e049a8cf3782ea85103466b4555ce8050",
        "w19-l3: 7c56e0e8c62293a85293e2765e29cbf97464c5b7a0810e9695a903b4f732541a 7dcab3cc72df74513be1412f018f57bc3d06e55d5dcfd02d97cb32f087c61279 31fbc825bc60408b8bf1acc6e1f0e5b10de266ed2df4da45ddf76fb09c55ad6c b0bf1fe695f501f9ef7b21dd8516ea74699436a4be2d3c9b4b4eadce1ed87db2 57ab1586f950d571adec978c3f3de7ce52456d38a1d464b37f1b8e430c043b65 aac9907ea7f723e077f5acfcffe30fff426c6ea6af241775c1a6e043d05d4891 835d8b48d1bf277bfbf76aceb4bd250a68d45f630c09039eb7c58a7f74def2b2",
        "w20-l2: add88fe9c4620ec634db951f50a3e2a5a2df82a5c5cd6bdfb9f4870a36068330 6e550155aa62a384288c4e95ae1d2d78e14694e2b6b65dc2ed0afb4346bd1490 5f1d128bd32fa41246c6efc7776dbcbe3581b31cbb5ae0c2518322ae0d6822d1 41b3729c44e8bdfbee4010e748f09cc5b9efb299c2406bc6a8a82f64da2d44c3 fb8b5f111225337a43df11932afaa1843d6d35ed99cfa73c192a06c0b03d9e60 77515b1d5e71acefcd21ed6c5b2da5bdd73a577ae085d3e8c9ed272da3771d4b 7439af33118c23f924c6d95dc91ce7a803ee076cbd4c9f8c5eaf56c891edc941",
        "w20-l3: b41b8c6d0298694433d11a260dad1227062b9803f0630634a7a57adb36204729 cd39e3ace89f1f31b44daa1ce5aa6583679fd02f41b4f33434a6f968247fbc92 31fbc825bc60408b8bf1acc6e1f0e5b10de266ed2df4da45ddf76fb09c55ad6c 41b3729c44e8bdfbee4010e748f09cc5b9efb299c2406bc6a8a82f64da2d44c3 ad3fe125301470de7e961bdf5b285ab6ff85233eb3a7391168fd8b582ce7a90f 2c250bf85abea09d50c0f4d4b70332bb5c1f657e06ffa86099a5717067ec19d0 8ca97def05c4d68a27ed0eb336e2d5186f64f3ba4de7a0d5e62c976bdf4ba101",
        "w21-l2: def4dd83033d3124aea629947be4b755b38ba3cdbc8cdcac475110861d69d1ef 8b8f1c4eddcc8d209c0d3e9f75ba11d1e7e9fbc8ea9cdd3923d511f9122807f4 5f1d128bd32fa41246c6efc7776dbcbe3581b31cbb5ae0c2518322ae0d6822d1 dd6a60181e9b5162daa1c0a91e0078d5e00ae31de01533de92fd7c6a22a678ad dcdff94a76cc96df8b5156f1e2a3ae61effeffee4a3d133a4c2c7dfc93a94438 f42048f3f773e0be1b9b7992c3ca0d578987d1b63dd4fd93f39d0a3637aa1a11 1eb7aaffb59373cce3985974b1261ec6481b5a558f9691d9b05b8d3f50c4624c",
        "w21-l3: 84b086d9342ea9ef5d5a6d533f48ea40acb501ca41148481843c6ee144a43934 6ac27eb79574885a3f29db481bafd30c4fe7b631b3d868a7bf085325702097c0 31fbc825bc60408b8bf1acc6e1f0e5b10de266ed2df4da45ddf76fb09c55ad6c dd6a60181e9b5162daa1c0a91e0078d5e00ae31de01533de92fd7c6a22a678ad e8ca8e1b25704001e0d679482ce563732618dfb91672688a5a75c728690f4598 63da0415e30367d5171445d6efc2c34515cc61841a6299082d45395b530e3009 62df0d07af29311f665bcd9a1380895c9879dfa1d278d329325b60d6d0e73d02",
    ];
    private static readonly string[] CorpusPayloadPins =
    [
        "w15-l2: 4d01f7a78a0fa779d977872603e908cd5b5ed66976d5a53a7c026ed872bc29ac 134a570fd9bbbbab0153fa0c2d5b94c28d73965fe4a7ef638237fc2aa2f713d5 bcd2db3d5dd18877ff5532ef9915961853b92e8ce23979302a3b76bbb90461ca f7c613b60cd0aab93307443ffd91515f701fcadb4aa497a4654f00944d638e7b 33d869cc0b1d27ce607d820138896941c428f2f8596381350567503b9a3a53f8 8eeb1396aebc61473ae3fc84ee8401af1198feb544c49a0835b4e6dd02dcdacd",
        "w15-l3: 7a550a348bda880fb589982554db93486f4b34e6dc0283d27118b068739a1b6d 640b23ccfd5a40d3090c47c7092515aff67789a427e4d285c6b58cdac3857da7 713b5ca1f840fc5481b5f4c23cb93ebd51eb15b249b2ff6767de02d4b86ff789 f24c7d7b9296ce43fb6989367809f44870a3807985ce3b334604425cab31fb68 b2f71a44e647ef9750ebe20c52eb5a87cac44374b920dec6bed9ce1776faf36f 66087212d7d8be7d89ae65ced1a42698140f5dbfafc3ce2d4364a7f9b5e41637",
        "w16-l2: 8018e08e44b3c6fea2c02bf264b23246b49201041883f9df7c61fb58016857d0 e1c5620038526594ffc3a2f8868e4a994a8be394182164248b25ee37b52db7e4 15f92e0406d579b9759f14f08b276a948877fc49ae13f82da30bfc02c37a905c d22eb45713e237827b8a80d9c76f2091efeae9a8dfc7cd61321cb16bf0e3169f 74ddbdb33967bf7edfca7c066fc4de81d4c5d5d13640a9afefc70302f5afd034 6589e5916ddd2ec050c92ca059455345817f1c74b1a20df59e82800be6805013",
        "w16-l3: e8164ceedd4b9c3cc50726f583280cc87b27e9461fa57bba497c4d4d60a77dbf cf5442ee6b2a6d1cbb0594b1d655ad3d315ca6b87fe0a1b5abcf4f347017b2cb bcfbf2545a4f5897a0afbdb0402349a7701d686bcae6d72675d762a5da29fad4 ed97a92ae4388f738b7318cd6e6766863ebd787b77d2fcc48c9232b89e48e97c d11807591c3a2f7647b5445eb762c067d0e669951ac5c8700a3a119f90f192d8 9a1815a7eaf60bc2ef6cdfab1cd83482dac4613fed577e2cb38156df24f1e882",
        "w17-l2: 0c184b6abca898bbeb55f970ee62d3f704530cfe7d10295ffe77b44c8ca42f07 68ae302731478cf03a92ba2f54770d1dc961f19d255a1dd29e7b9f4ec7c58c38 9a9b8902d9257df940cabb344ab88acb3c8b153cf1d4b11f574cb09b969738a5 6d2b3347297c7ad19051a33a1ed14534ea64aa4399c6420e5718f0728789534e 4dc9de27b6ca956026f4b0fb2f9271f00a60d8e89785c4eec1a79a15b8defed7 38f8ef9d6765a47c54f6a57b48ca6be2dc75e1f3c5bdd148526e9a76c9a24e0f",
        "w17-l3: 64b718f1b23caf8a92cd8633cd65f25000bb8f45f2fd5b833b97ad96c26a5341 ac7c4457de2431e952c7b7c077a93c2d3967451f40613e7b6d559d7375f78d63 589cc8b4710dc4f2e9c4836b4ccfe887f3770a247f6ae44a32cb31b1c2d21403 fa0de69bab5d9f211674cdecdcb7b11c730e503679dbbecd2d9914a6f23072c5 061e7f82f50bf560dc93025ee577e751436cea9f90fb011c0b5de71c29dce5ea 54022214568a681879cce1c9078f16c269558b70d5eaba918c3354fda9906f94",
        "w18-l2: 922058e41ecac1663d94e18b7a207119ddac6b94ec24b3e8ec6357a3c729c8de 20c035df7b44dc6ac699457219bfc0516625acbd74e0859cf448a8cbf899a40b 2bebd5de0b1e104702e424057e40965f9f3d2b897ba3ce8b2606fd609c71c2a0 cd2b7e49134ae2eac1bd889f211e3c97af19408fff623b2be8dd9f08b5a78513 fe79fddc72b8f236ac1e2ab94104119dad3c980bf79d92a9f1feea18f610cc6a 5879df877a634e4906fbd334bf733ee44877351be1df7e2811c337f6ca2fd642",
        "w18-l3: 63c7bb85e68a176bef1037e6167d14f3306e2d6b5c14bdbb6ff7509685289fd4 c15828b15a1ee1210052a17e0f09a96f3537fbd7323b2dccc25dfe8a3af4ee05 efdac97474fec637cae992d80df6c51e980e85b5f2748831990e250357463baf 9a8d033240e696cda3eef24b1c008fe4f471efebbea324efc3af10fc126f1ee2 f409a54b8aa378fc7bd6e5dfd6bb31515da27ca2c0e078628adef5ef173c9dd4 bbf1a3cf1b8e5c9dfe5ad9b0d3b5619c88195a2dee349bce7f088cf432c10947",
        "w19-l2: 3efd16155164a878faf567773dc55856167c737349a5905d6ff5d091cf724227 9b222b8f608d8a59bfe503a855ec3a91858fb16fe3f75fe8480765da8eafc71e 9c41962cd2be7c26e1fecde6ec5d7972a42063d1323c61b10340025be1dcd3c4 cba82e469c9748695fafd4367159f91b912d6726e1a408f37325c17bae7f6f07 336c18b5ed7537ec084f1c9bc06fa1ac23629fff8f56107b75be894e6b2e64bc d23e31e11c302dcc3395b4a926bf2707c3e3d783a040731649c8c222e384c832",
        "w19-l3: 5ae02c5aa4f7183d2a0c4afee6cf8b18896f0e26782d17aa68461fdb254fc5ce 6a1a7b99ccd4286c426f9946125f62f29dea7cfc6f7377b0f53133fd89532f4f f2cfb37674af9c65f48eca8956e2b920f0feb0505b751f6a251591b3cccd6a30 1aaa1fe5b8b8cc7c2e9a7227774eecdb6dc3556ae44af4b0781b2c8fe787e192 45a2322f5a61e2eca76dd13e0e47a7f39f18f6eb00c2b9e5c253a419e945a260 f7698a21888ccb0474f75fa951b8e558efbf0980058f4a61884a97b36e2d5103",
        "w20-l2: 75e833393d67d27364f3079e1f40763387a2f285fb59571fe8df7954da10915a ba4a32fbb8863cbd64d3b64c4b2fd02d95a9654e7450ab105ea2a3961cb814fb 2a0636d12d06ec4db63789a20902c938532da55cc859ecfc72ecf3897eb904ca 6718b13316b71261dac5dc0dc9992865de8b843ec8fe4b8104474078d699c70e 8ccb48392aee1cf9291469da705471885abe6fc39b353105e3d59db36d9c65ae f336b47be624d9b09c95af87b91cf7c8b94337db489b595162ac0cfb5cbdbd0a",
        "w20-l3: 388932efda0db8e7e26fa2938e8f6d4109d0f70550b1b0c1660848875d2a0f78 aa2aeefb2f1da23cb3b579efca9c789f079abdcd52dca8064d7a4d7e249b23e0 de5ee46a803b6b42e0ec8213840223ad48f31a7cc1245ffbb8aec936dc70e225 ea20aeff1cfa83c769932e46b88d14263cca065d280ca56930a38b14cc699875 d76f1ddd7cb087f544e243838b9b0717bac07c578172896365a807f04b69cd45 81f96460e6fd32004a87709737988f52e133e7dbb47d6cfc73b2f0458ca8bd2f",
        "w21-l2: 39de96df2b557d5c38456a12cb8dde452ea8c3e94a2fce75e9ba729834e6cded d65f3b7a551faad6c6ccf8d88a28211345ecc35a1763bf237ee1bfc7bdd65ec0 a619f016a7e57187dd86f78b1d7c0931b9a98b75c515c8633d817c1aa8b11136 3c5f44f3d5af1fe56439c5b9ea4e41dad918cfc92f099fbb27c021126c922c18 06aceeb22ec89e44031507fb4c7f218bffdf4da4af1ee12da8da9b3d63d30c10 1830f2563c50eb5cdd4c45e00d9a31df45c34f81b911a58166e1b9dbfa30f7fb",
        "w21-l3: 0fdf5fc26bccd0c4d95c9d5cc29d7815f99372b1d08bd9afcd2b04b23e8d8c56 3a977da2edc6ce96199161af2cefb1a7878ff076f2d5b2daac72a124f7635eaa c06deb9314836301a3f815bbca2234caa9849d2a8ad60a642e4188f293fd3481 4c240b6be36c23ad97e0e18f6479e0791ff9922afc44edeb2a39e8efbbb5dec6 3e294cda8e8b05ad51888a3a5ae6189fa730ac8ccb20fd81693d5cc07d7afb25 09fcc130d155fff9cbfe5b4d4a5a413889e094e2c7307b6989569f5a8bd333dd",
    ];

    [Fact]
    public void Output_is_identical_across_runs_and_platforms()
    {
        var encoder = new CabLzxEncoder();
        var builtins = CabFixtureInputs.All().Where(item => item.Number is >= 1 and <= 7).ToArray();
        for (int window = 15; window <= 21; window++)
            foreach (CabLzxLevel level in new[] { CabLzxLevel.Normal, CabLzxLevel.Best })
            {
                string[] pins = Pins(BuiltinPayloadPins, window, level, builtins.Length);
                for (int i = 0; i < builtins.Length; i++)
                    for (int repeat = 0; repeat < 2; repeat++)
                    {
                        using var source = new MemoryStream(builtins[i].Bytes, writable: false);
                        Assert.Equal(pins[i], PayloadHash(encoder, window, level, source, source.Length,
                            Convert.ToHexStringLower(SHA256.HashData(builtins[i].Bytes))));
                    }
            }

        string? corpusDirectory = Environment.GetEnvironmentVariable("FILECAT_CAB_CORPUS_DIR");
        if (string.IsNullOrWhiteSpace(corpusDirectory)) return;
        using var record = JsonDocument.Parse(File.ReadAllBytes(LocateCorpusRecord()));
        var items = record.RootElement.GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal(6, items.Length);
        var files = new string[items.Length];
        var lengths = new long[items.Length];
        for (int i = 0; i < items.Length; i++)
        {
            files[i] = Path.Combine(corpusDirectory, items[i].GetProperty("file").GetString()!);
            lengths[i] = items[i].GetProperty("bytes").GetInt64();
            using var source = File.OpenRead(files[i]);
            Assert.Equal(lengths[i], source.Length);
            Assert.Equal(items[i].GetProperty("sha256").GetString(),
                Convert.ToHexStringLower(SHA256.HashData(source)));
        }
        for (int window = 15; window <= 21; window++)
            foreach (CabLzxLevel level in new[] { CabLzxLevel.Normal, CabLzxLevel.Best })
            {
                string[] pins = Pins(CorpusPayloadPins, window, level, files.Length);
                for (int i = 0; i < files.Length; i++)
                    for (int repeat = 0; repeat < 2; repeat++)
                    {
                        using var source = File.OpenRead(files[i]);
                        Assert.Equal(pins[i], PayloadHash(encoder, window, level, source, lengths[i],
                            items[i].GetProperty("sha256").GetString()!));
                    }
            }
    }

    private static string[] Pins(string[] rows, int window, CabLzxLevel level, int count)
    {
        string[] parts = rows[(window - 15) * 2 + (int)level - 2].Split(' ',
            StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal($"w{window}-l{(int)level}:", parts[0]);
        Assert.Equal(count + 1, parts.Length);
        return parts[1..];
    }

    private static string PayloadHash(CabLzxEncoder encoder, int window, CabLzxLevel level,
        Stream source, long length, string expectedPlainSha256)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var plainHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var decoder = new CabLzxDecoder(window);
        byte[] decoded = new byte[CabFormat.FrameBytes];
        long plainBytes = 0;
        encoder.Encode(window, level, source, length,
            (payload, plain) =>
            {
                hash.AppendData(payload.Span);
                decoder.DecodeBlock(payload.Span, decoded.AsSpan(0, plain));
                plainHash.AppendData(decoded.AsSpan(0, plain));
                plainBytes += plain;
            }, TestContext.Current.CancellationToken);
        decoder.FinishFolder();
        Assert.Equal(length, plainBytes);
        Assert.Equal(expectedPlainSha256, Convert.ToHexStringLower(plainHash.GetHashAndReset()));
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    private static string LocateCorpusRecord()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "FileCat.slnx")))
            directory = directory.Parent;
        if (directory is null) throw new FileNotFoundException("The checkout is required for the CAB corpus test.");
        return Path.Combine(directory.FullName, "docs", "validation", "cab-archive", "CORPUS.json");
    }
}

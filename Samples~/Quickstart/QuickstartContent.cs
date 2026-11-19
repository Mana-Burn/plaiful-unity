using Newtonsoft.Json.Linq;
using UnityEngine;

namespace PlaifulSdk.Samples
{
    /// <summary>
    /// Quickstart, part 1: start Plaiful, sign a player in, list one agent's records and show the first record's
    /// image. Add it to an empty GameObject, set <see cref="agent"/>, and press Play.
    /// </summary>
    public sealed class QuickstartContent : MonoBehaviour
    {
        [Tooltip("A SmartBuilder agent of your product, by its bare name (Window > Plaiful > Validate setup lists them).")]
        [SerializeField] private string agent = "npc-portraits";

        [Tooltip("Sign in as an anonymous player of the product's game Firebase project (a stand-in until Plaiful.Auth).")]
        [SerializeField] private bool signInAnonymously = true;

        private string _status = "Starting...";
        private int _count;
        private Texture2D _image;

        private async void Start()
        {
            var started = await Plaiful.StartAsync();
            if (!started.Ok)
            {
                _status = started.Error.Message;
                return;
            }

            if (signInAnonymously)
            {
                var player = new AnonymousTokenProvider(Plaiful.Settings.firebase.webApiKey);
                var signedIn = await player.SignInAsync();
                if (!signedIn.Ok)
                {
                    _status = "Sign-in failed: " + signedIn.Error.Message;
                    return;
                }

                Plaiful.TokenProvider = player;
            }

            var records = await Plaiful.Content.ListAsync(agent);
            if (!records.Ok)
            {
                _status = "Couldn't list " + agent + ": " + records.Error;
                return;
            }

            _count = records.Value.Count;
            JObject withImage = null;
            foreach (var record in records.Value)
            {
                if (AssetUrls.HasFile(record))
                {
                    withImage = record;
                    break;
                }
            }

            if (withImage == null)
            {
                _status = _count + " records, none with an image yet.";
                return;
            }

            var image = await Plaiful.Assets.LoadTextureAsync(withImage);
            if (!image.Ok)
            {
                _status = "Couldn't load " + AssetUrls.UuidOf(withImage) + "'s image: " + image.Error;
                return;
            }

            _image = image.Value;
            _status = _count + " " + agent + " records; showing " + AssetUrls.UuidOf(withImage) + ".";
        }

        private void OnGUI()
        {
            GUILayout.BeginArea(new Rect(16, 16, Screen.width - 32, Screen.height - 32));
            GUILayout.Label("Plaiful " + Plaiful.Environment.ToId() + " / " + (Plaiful.Settings.productId ?? "no product"));
            GUILayout.Label(_status);
            if (_image != null)
            {
                var height = Mathf.Min(Screen.height - 96, 512);
                var width = height * _image.width / (float)_image.height;
                GUILayout.Box(_image, GUILayout.Width(width), GUILayout.Height(height));
            }

            GUILayout.EndArea();
        }

        private void OnDestroy()
        {
            if (_image != null) Destroy(_image);
        }
    }
}

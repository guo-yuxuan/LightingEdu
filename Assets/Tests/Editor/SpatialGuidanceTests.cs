using NUnit.Framework;
using OpenAIRealtime.Json;
using SpatialGuidance.Models;
using SpatialGuidance.Placement;
using SpatialGuidance.Realtime;
using UnityEngine;

namespace SpatialGuidance.Tests
{
    public sealed class SpatialGuidanceTests
    {
        private static GuidanceCaptureContext CenteredContext()
        {
            return new GuidanceCaptureContext
            {
                CameraPose = new Pose(Vector3.zero, Quaternion.identity),
                FocalLength = new Vector2(1000f, 1000f),
                PrincipalPoint = new Vector2(640f, 480f),
                SensorResolution = new Vector2Int(1280, 960),
                CameraResolution = new Vector2Int(1280, 960),
                EncodedImageSize = new Vector2Int(768, 576),
            };
        }

        [Test]
        public void ImageCoordinatesFlipTopLeftYToViewportY()
        {
            Vector2 viewport = PlacementPositionResolver.ImageToViewportPoint(0.4f, 0.2f);
            Assert.That(viewport.x, Is.EqualTo(0.4f).Within(0.0001f));
            Assert.That(viewport.y, Is.EqualTo(0.8f).Within(0.0001f));
        }

        [Test]
        public void CenterViewportProducesCapturedCameraForwardRay()
        {
            GuidanceCaptureContext context = CenteredContext();
            context.CameraPose = new Pose(new Vector3(1f, 2f, 3f), Quaternion.Euler(0f, 30f, 0f));

            Ray ray = PlacementPositionResolver.CalculateCapturedRay(new Vector2(0.5f, 0.5f), context);

            Assert.That(Vector3.Distance(ray.origin, context.CameraPose.position), Is.LessThan(0.0001f));
            Assert.That(Vector3.Angle(ray.direction, context.CameraPose.rotation * Vector3.forward), Is.LessThan(0.01f));
        }

        [Test]
        public void FreeSpaceUsesRayOriginPlusClampedDistanceWithoutConfirmation()
        {
            GameObject go = new GameObject("ResolverTest");
            try
            {
                PlacementPositionResolver resolver = go.AddComponent<PlacementPositionResolver>();
                LightPlacementSuggestion suggestion = new LightPlacementSuggestion
                {
                    ImageX = 0.5f,
                    ImageY = 0.5f,
                    DepthMode = PlacementDepthMode.FreeSpace,
                    HasDistance = true,
                    DistanceMeters = 20f,
                    Confidence = 0.9f,
                };

                PlacementResolution result = resolver.Resolve(suggestion, CenteredContext());

                Assert.That(result.Success, Is.True);
                Assert.That(result.DistanceAlongRay, Is.EqualTo(8f).Within(0.0001f));
                Assert.That(Vector3.Distance(result.WorldPosition, new Vector3(0f, 0f, 8f)), Is.LessThan(0.0001f));
                Assert.That(result.NeedsConfirmation, Is.False);
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void InvalidHexFallsBackToKelvinDisplayColor()
        {
            LightPlacementSuggestion suggestion = new LightPlacementSuggestion
            {
                ColorTemperatureKelvin = 4300,
                ColorHex = "not-a-color",
            };

            Color color = suggestion.ResolveDisplayColor(out bool estimated);

            Assert.That(estimated, Is.True);
            Assert.That(color.r, Is.InRange(0f, 1f));
            Assert.That(color.g, Is.InRange(0f, 1f));
            Assert.That(color.b, Is.InRange(0f, 1f));
        }

        [Test]
        public void TargetPlacementToolUsesCompactEquipmentSchema()
        {
            var tool = new ShowTargetEquipmentPlacementTool(null);
            var properties = tool.ParametersSchema["properties"] as JObject;

            Assert.That(tool.Name, Is.EqualTo("show_light_placement"));
            Assert.That(properties, Is.Not.Null);
            Assert.That(properties["equipment_type"], Is.Not.Null);
            Assert.That(properties["placement_description"], Is.Not.Null);
            Assert.That(properties["brightness_percent"], Is.Null);
            Assert.That(properties["color_temperature_k"], Is.Null);
        }

        [Test]
        public void TargetPlacementDescriptionIsSingleLineAndEquipmentPrefixed()
        {
            string description = ShowTargetEquipmentPlacementTool.FormatPlacementDescription(
                "黑旗",
                " 石膏像右侧约半米，\n与面部平行 ");

            Assert.That(description, Is.EqualTo("黑旗：石膏像右侧约半米， 与面部平行"));
        }
    }
}

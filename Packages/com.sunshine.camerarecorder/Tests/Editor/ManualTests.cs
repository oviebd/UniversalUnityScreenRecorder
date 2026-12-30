using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using NUnit.Framework;
using SunShine.CameraRecorder.UI;

namespace SunShine.CameraRecorder.Tests
{
    /// <summary>Fails when something public is added or renamed and the manual does not say so.</summary>
    public class ManualTests
    {
        const BindingFlags PublicMembers =
            BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

        static readonly Type[] s_types =
        {
            typeof(CameraRecorder), typeof(RecorderSettings), typeof(RecorderException), typeof(CameraRecorderBehaviour),
            typeof(RecorderState), typeof(RecorderErrorCode), typeof(RecorderCapabilities), typeof(RecorderQuality),
            typeof(RecorderCodec), typeof(RecordingGallery)
        };

        [TestCaseSource(nameof(s_types))]
        public void ManualNamesEveryPublicMember(Type type)
        {
            string manual = File.ReadAllText(Path.GetFullPath("Packages/com.sunshine.camerarecorder/Documentation~/Manual.md"));
            string[] missing = type.GetMembers(PublicMembers)
                .Where(member => !(member is Type) && !(member is ConstructorInfo) && !(member is MethodInfo method && method.IsSpecialName))
                .Select(member => member.Name)
                .Where(name => name != "value__" && !Regex.IsMatch(manual, $@"\b{name}\b"))
                .Distinct().ToArray();
            Assert.IsEmpty(missing, $"Manual.md does not name these members of {type.Name}: {string.Join(", ", missing)}");
        }
    }
}

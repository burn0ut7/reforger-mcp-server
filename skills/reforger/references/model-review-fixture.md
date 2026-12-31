# Reproducible model views in embedded Play

Use this optional fixture for [in-world model review](model-workflow.md#required-in-world-test) when a repeatable camera, a particular visual LOD or fixed exposure is needed. **The helper is optional. A lit in-world test is required for visual acceptance.** A standalone Workbench model preview only verifies the import. Place and inspect the asset in an active World Editor scene or a running game world. Use Play or the game for runtime effects and behaviour. This component places a separate mesh in the loaded world. It also frames an existing assembled object when `Show` is omitted. It does not load a prefab, drive its controls, change weather or override every child on a host.

## Prepare once

1. Use [your own isolated Workbench instance](workbench-workflow.md#use-your-own-workbench) with a disposable offline test addon that loads the art. Keep the fixture outside production. Copy the Enforce block below into the test addon's `Scripts/Game/RFM_ModelReviewComponent.c`. Reload Game scripts and check for errors.
2. In a clean test world with an ordinary active camera, put a stationary `GenericEntity` named `RFM_Bench` at the review origin. Add `RFM_ModelReviewComponent` to it. The Reforger MCP entity tools support creating the entity, inspecting it for an edit token and adding the component via `workbench_edit_entity`. Alternatively spawn a test prefab containing the component in your test harness and give its entity that name. Avoid saving to a shared world.
3. Record the known prior exposure mode and any manual value. Use a test camera with known automatic exposure when possible. Keep the world and lighting stable. Add neutral controls, a reflective reference and a known size as described in the model guide. The [scale and material reference](model-reference-strip.md) includes a Blender MCP generator and test procedure. Start embedded Play and allow the original camera to initialize.

## Repeat a view

Call `workbench_runtime_call` directly with the instance's process ID, entity name `RFM_Bench`, component type `RFM_ModelReviewComponent` and return type `string`. Use typed arguments and inspect every returned message. All offsets are metres relative to the bench origin in world axes. Centre the initial view on the local bounds, adjusted for pose and offset. Start roughly two visible spans away, then frame the closest intended, typical and distant views. A 0.3 m prop, 2 m statue and 12 m facade might start at 0.6, 4 and 24 m respectively. Include overhead or interior views where appropriate. A vertical view uses world +Z as image up. The helper sets the near plane to 1% of the aim distance, clamped to 1–100 mm. Inspect clipping again with the production camera.

| Method | Arguments in order | Evidence |
| --- | --- | --- |
| `Show` | string GUID-qualified XOB from the actual import, vector world-axis offset [0,0,0] m, vector `SetAngles` rotation [0,0,0] degrees | Mesh identity and local bounds at unit scale. Only a successful call replaces the fixture's preview. Reject the view if loading failed. |
| `Reference` | string GUID-qualified control XOB, vector position, vector rotation | Add a second, independent reference at LOD0. Place it beside the subject under the same light. |
| `HideReference` | none | Remove only that control for a clean view. |
| `Frame` | vector [1,1.5,4], vector [0,1,0], float 45 | Eye, target and vertical FOV in degrees. Adjust to the real size. Use the same aim and FOV for distance comparisons. |
| `ReadView` | none | Check the active camera, pose and actual HDR brightness in a later call after settling. |
| `Projection` | none | Equal lengths across and up should project equally in the viewport. Check that the saved image preserves that aspect with a visible round or square reference. |
| `Exposure` | float from the settled baseline or −1 for auto | Check a later `ReadView`. Reject clipped patches or overrides by another controller. This does not lock white balance. |
| `Level` | int 0, then each confirmed level in turn, then −1 | Request one level on the isolated mesh. Capture **between** calls after settling. Confirm rendered changes. A request alone does not identify the rendered level. |
| `Clear` | float −1 for previous auto, or the known previous manual value | Remove both test meshes and restore the prior view. Confirm the original camera and exposure visually. Stop isolated Play if another camera took over. |

Check that the sun, shadows and sky make sense for the intended time before judging colour. Record the weather and local time as the engine actually reports them. Start in automatic exposure and let the camera settle. Request `ReadView` again in a separate call. If the value is drifting, the lighting changed or the image is almost black, discard the sample and establish a fresh baseline. For a controlled comparison hold that baseline with `Exposure`, measure it again after the next rendered frame and repeat the same pose. Start a fresh baseline for substantially different light levels. Do not carry a fixed value from a night scene into daylight or reuse a number from another project. Return to auto for a normal gameplay check and verify it with a later reading before `Clear`.

Capture original in-world PNGs with the Reforger MCP capture tools for this specific instance. Include an establishing view showing position, environment and shadow context. Record the world, resource, date or revision, settings and reviewer. If this evidence is missing, leave visual acceptance open. A single batched call does not render intermediate steps. Match the world viewport inside the capture. A desktop-resolution frame can stretch the render on a docked viewport. Reject distorted frames for measurement. For a dedicated render test that already uses `System.MakeScreenshotRawData`, compare its requested destination to `WorkspaceWidget.GetWidth()` and `GetHeight()`. A desktop-sized source may need viewport-sized output. Verify the callback, the saved image dimensions and the reference shape before accepting it.

### Compare a transition

1. With `Level(-1)`, move the eye towards the target and back at constant FOV. For a zoom test reuse the exact `Frame(eye, target, fov)` vectors and change only the vertical FOV. Sweep both ways through the player's range, then use smaller steps around any visible change. Save the two views bracketing it.
2. Freeze one of those views. Request the neighbouring levels in turn, then return to the first. Capture after each settles. Flip between the frames and compare the same small region against stable nearby surfaces under the [LOD appearance criteria](model-workflow.md#make-useful-lods). If the whole frame shifts, recheck `ReadView`, lighting and exposure before judging the part.
3. Return to `Level(-1)` and replay the original movement and zoom. For host-only review skip `Show` and `Level` and inspect the actual assembly with the same `Frame` calls. Test attachments and animation on their real owners. Call `Clear` before stopping Play and discard the temporary scene changes.

## Enforce component

```c
#ifdef WORKBENCH
[ComponentEditorProps(category: "Tools/Model Review", description: "Local model inspection in a test world")]
class RFM_ModelReviewComponentClass : ScriptComponentClass
{
}

class RFM_ModelReviewComponent : ScriptComponent
{
	protected IEntity m_Model;
	protected IEntity m_Reference;
	protected CameraBase m_Eye;
	protected CameraBase m_Previous;

	// Offsets are in world axes, relative to the stationary review entity.
	string Show(string resourceName, vector offset, vector angles)
	{
		return PlaceMesh(resourceName, offset, angles, false);
	}

	// Optional scale and material check. The reference keeps its highest level.
	string Reference(string resourceName, vector offset, vector angles)
	{
		return PlaceMesh(resourceName, offset, angles, true);
	}

	string HideReference()
	{
		if (m_Reference)
		{
			m_Reference.SetFixedLOD(-1);
			delete m_Reference;
		}

		return "Reference removed";
	}

	protected string PlaceMesh(string resourceName, vector offset, vector angles, bool isReference)
	{
		if (!resourceName.StartsWith("{") || !resourceName.EndsWith(".xob"))
			return "Expected a GUID-qualified .xob";

		Resource asset = Resource.Load(resourceName);
		if (!asset || !asset.IsValid() || !asset.GetResource().ToMeshObject())
			return "Unresolved mesh";

		IEntity model = GetGame().SpawnEntity(GenericEntity, GetOwner().GetWorld());
		if (!model)
			return "Spawn failed";

		model.SetObject(asset.GetResource().ToMeshObject(), "");
		model.SetOrigin(GetOwner().GetOrigin() + offset);
		model.SetAngles(angles);
		if (isReference)
		{
			HideReference();
			m_Reference = model;
			model.SetFixedLOD(0);
		}
		else
		{
			if (m_Model)
				delete m_Model;
			m_Model = model;
			model.SetFixedLOD(-1);
		}

		model.Update();

		vector low, high;
		model.GetBounds(low, high);
		return string.Format("%1 at %2, bounds %3 to %4", resourceName, model.GetOrigin(), low, high);
	}

	// Supply only levels confirmed on this import. This call requests a level.
	string Level(int index)
	{
		if (!m_Model || index < -1)
			return "Check the model and index";

		m_Model.SetFixedLOD(index);
		return string.Format("Requested LOD %1", index);
	}

	string Frame(vector eye, vector aim, float fov)
	{
		vector forward = aim - eye;
		if (forward.LengthSq() < 0.000001 || fov < 1 || fov > 150)
			return "Invalid view";

		float nearPlane = Math.Clamp(forward.Length() * 0.01, 0.001, 0.1);
		forward.Normalize();
		vector up = vector.Up;
		if (Math.AbsFloat(forward[1]) > 0.9999)
			up = "0 0 1";

		CameraManager cameras = GetGame().GetCameraManager();
		if (!cameras)
			return "Missing camera manager";

		if (!m_Eye)
		{
			m_Previous = cameras.CurrentCamera();
			if (!m_Previous)
				return "Wait for a normal camera first";

			m_Eye = CameraBase.Cast(GetGame().SpawnEntity(CameraBase, GetOwner().GetWorld()));
			if (!m_Eye)
				return "Camera spawn failed";
		}
		else if (cameras.CurrentCamera() != m_Eye)
			return "Another camera took over";

		vector pose[4];
		Math3D.DirectionAndUpMatrix(forward, up, pose);
		pose[3] = GetOwner().GetOrigin() + eye;
		m_Eye.SetWorldTransform(pose);
		m_Eye.SetFOVDegree(fov);
		m_Eye.SetNearPlane(nearPlane);
		if (cameras.CurrentCamera() != m_Eye)
			cameras.SetCamera(m_Eye);

		m_Eye.ApplyTransform(0);
		return ReadView();
	}

	string ReadView()
	{
		if (!m_Eye || GetGame().GetCameraManager().CurrentCamera() != m_Eye)
			return "Review camera inactive";

		BaseWorld world = GetOwner().GetWorld();
		int id = world.GetCurrentCameraId();
		if (id < 0)
			return "No render camera";

		vector pose[4];
		world.GetCamera(id, pose);
		return string.Format("Camera %1 at %2, forward %3, vertical FOV %4, HDR %5", id, pose[3], pose[2], m_Eye.GetVerticalFOV(), world.GetCameraHDRBrightness(id));
	}

	// Project equal lengths at identical depth to catch stretched evidence.
	string Projection()
	{
		if (!m_Eye || GetGame().GetCameraManager().CurrentCamera() != m_Eye)
			return "Review camera inactive";

		BaseWorld world = GetOwner().GetWorld();
		int id = world.GetCurrentCameraId();
		if (id < 0)
			return "No render camera";

		WorkspaceWidget workspace = GetGame().GetWorkspace();
		int w = workspace.GetWidth();
		int h = workspace.GetHeight();
		vector pose[4];
		world.GetCamera(id, pose);
		vector p = pose[3] + pose[2];
		vector c = world.ProjectWorldToViewport(p, id, w, h);
		vector x = world.ProjectWorldToViewport(p + pose[0] * 0.1, id, w, h);
		vector y = world.ProjectWorldToViewport(p + pose[1] * 0.1, id, w, h);
		return string.Format("%1x%2, 0.1 m at 1 m projects to %3 x %4 px", w, h, Math.AbsFloat(c[0]-x[0]), Math.AbsFloat(c[1]-y[1]));
	}

	string Exposure(float value)
	{
		if (!m_Eye || GetGame().GetCameraManager().CurrentCamera() != m_Eye || (value <= 0 && value != -1))
			return "Check active view and exposure";

		BaseWorld world = GetOwner().GetWorld();
		int id = world.GetCurrentCameraId();
		if (id < 0)
			return "No render camera";

		world.SetCameraHDRBrightness(id, value);
		return ReadView();
	}

	string Clear(float restoreExposure)
	{
		if (restoreExposure <= 0 && restoreExposure != -1)
			return "Supply the known previous mode";

		HideReference();
		if (m_Model)
		{
			m_Model.SetFixedLOD(-1);
			delete m_Model;
		}

		CameraManager cameras = GetGame().GetCameraManager();
		if (m_Eye && cameras.CurrentCamera() == m_Eye)
		{
			if (!m_Previous)
				return "Prior camera missing, stop the isolated Play session";

			if (GetOwner().GetWorld().GetCurrentCameraId() < 0)
				return "Missing render camera, stop the isolated Play session";

			Exposure(restoreExposure);
			cameras.SetCamera(m_Previous);
			if (cameras.CurrentCamera() != m_Previous)
				return "Prior camera not active, stop the isolated Play session";

			m_Previous.ApplyTransform(0);
		}
		else if (m_Eye)
			return "Active camera changed, stop the isolated Play session";

		if (m_Eye)
			delete m_Eye;
		m_Previous = null;
		return "Review cleared";
	}
}
#endif
```

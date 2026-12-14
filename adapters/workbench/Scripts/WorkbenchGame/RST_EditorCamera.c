#ifdef WORKBENCH
class RST_EditorCameraRequest : JsonApiStruct
{
	string token;
	string build;
	string world;
	bool move;
	float px, py, pz;
	float dx, dy, dz;

	//------------------------------------------------------------------------------------------------
	void RST_EditorCameraRequest()
	{
		RegV("token");
		RegV("build");
		RegV("world");
		RegV("move");
		RegV("px");
		RegV("py");
		RegV("pz");
		RegV("dx");
		RegV("dy");
		RegV("dz");
	}
}

class RST_EditorCameraResponse : JsonApiStruct
{
	string adapterBuild = "__RST_ADAPTER_BUILD__";
	string token;
	string state;
	string world;
	float px, py, pz;
	float dx, dy, dz;

	//------------------------------------------------------------------------------------------------
	void RST_EditorCameraResponse()
	{
		RegV("adapterBuild");
		RegV("token");
		RegV("state");
		RegV("world");
		RegV("px");
		RegV("py");
		RegV("pz");
		RegV("dx");
		RegV("dy");
		RegV("dz");
	}
}

class RST_EditorCamera : NetApiHandler
{
	//------------------------------------------------------------------------------------------------
	override JsonApiStruct GetRequest()
	{
		return new RST_EditorCameraRequest();
	}

	//------------------------------------------------------------------------------------------------
	override JsonApiStruct GetResponse(JsonApiStruct request)
	{
		RST_EditorCameraRequest input = RST_EditorCameraRequest.Cast(request);
		RST_EditorCameraResponse response = new RST_EditorCameraResponse();
		response.token = input.token;
		response.state = "adapter_mismatch";
		if (input.build != response.adapterBuild || input.token.IsEmpty())
			return response;

		response.state = "world_unavailable";
		WorldEditor editor = Workbench.GetModule(WorldEditor);
		if (!editor || !GetGame())
			return response;

		if (GetGame().InPlayMode())
		{
			response.state = "in_play";
			return response;
		}

		WorldEditorAPI api = editor.GetApi();
		if (!api || !api.GetWorld())
			return response;

		api.GetWorldPath(response.world);
		if (input.move)
		{
			response.state = "world_changed";
			if (input.world != response.world)
				return response;

			vector direction = Vector(input.dx, input.dy, input.dz);
			response.state = "invalid_direction";
			if (direction.LengthSq() < 0.99 || direction.LengthSq() > 1.01)
				return response;

			api.SetCamera(Vector(input.px, input.py, input.pz), direction);
			response.state = "dispatched";
			return response;
		}

		vector transform[4];
		api.GetWorld().GetCurrentCamera(transform);
		response.px = transform[3][0];
		response.py = transform[3][1];
		response.pz = transform[3][2];
		response.dx = transform[2][0];
		response.dy = transform[2][1];
		response.dz = transform[2][2];
		response.state = "observed";
		return response;
	}
}
#endif

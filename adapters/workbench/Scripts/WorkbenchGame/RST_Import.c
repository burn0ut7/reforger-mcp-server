#ifdef WORKBENCH
class RST_ImportRequest : JsonApiStruct
{
	string token;
	string build;
	string action;
	string root;
	string file;

	//------------------------------------------------------------------------------------------------
	void RST_ImportRequest()
	{
		RegV("token");
		RegV("build");
		RegV("action");
		RegV("root");
		RegV("file");
	}
}

class RST_ImportResponse : JsonApiStruct
{
	string adapterBuild = "__RST_ADAPTER_BUILD__";
	string token;
	string state;
	string resource;

	//------------------------------------------------------------------------------------------------
	void RST_ImportResponse()
	{
		RegV("adapterBuild");
		RegV("token");
		RegV("state");
		RegV("resource");
	}
}

// One source file per request. root is the addon folder with a trailing slash, file is relative to it.
class RST_Import : NetApiHandler
{
	//------------------------------------------------------------------------------------------------
	override JsonApiStruct GetRequest()
	{
		return new RST_ImportRequest();
	}

	//------------------------------------------------------------------------------------------------
	override JsonApiStruct GetResponse(JsonApiStruct request)
	{
		RST_ImportRequest input = RST_ImportRequest.Cast(request);
		RST_ImportResponse response = new RST_ImportResponse();
		response.token = input.token;
		response.state = "adapter_mismatch";
		if (input.build != response.adapterBuild || input.token.IsEmpty())
			return response;

		response.state = "unavailable";
		ResourceManager manager = Workbench.GetModule(ResourceManager);
		if (!manager)
			return response;

		string path = input.root + input.file;
		if (input.action == "register")
		{
			response.state = "refused";
			if (!manager.RegisterResourceFile(path, true))
				return response;
		}
		else
		{
			manager.RebuildResourceFile(input.file, "PC", false);
		}

		response.state = "done";
		MetaFile meta = manager.GetMetaFile(path);
		if (meta)
			response.resource = meta.GetResourceID();

		return response;
	}
}
#endif

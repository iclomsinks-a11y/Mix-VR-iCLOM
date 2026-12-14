export const onRequestGet = async () => {
  return new Response(
    JSON.stringify({
      ok: true,
      service: 'Mix VR iCLOM — AR & Diminished Reality',
      domain: 'iclomvr.gestarian.com',
      status: 'healthy',
      timestamp: new Date().toISOString()
    }),
    {
      status: 200,
      headers: {
        'Content-Type': 'application/json; charset=utf-8',
        'Cache-Control': 'no-store'
      }
    }
  );
};

echo_aec_sources = ['EchoCore.cpp', 'Aec3.cpp']
echo_aec_args = platform_cflags + ['-DWIN32_LEAN_AND_MEAN', '-DWEBRTC_APM_DEBUG_DUMP=0']

executable('EchoAec',
  'Main.cpp', echo_aec_sources,
  dependencies: [audio_processing_dep, os_deps],
  include_directories: webrtc_inc,
  cpp_args: echo_aec_args,
  link_args: ['/Brepro'],
  install: false,
)

shared_library('huiyi_aec',
  'EchoDll.cpp', echo_aec_sources,
  dependencies: [audio_processing_dep, os_deps],
  include_directories: webrtc_inc,
  cpp_args: echo_aec_args,
  link_args: ['/Brepro'],
  vs_module_defs: 'huiyi_aec.def',
  install: false,
  name_prefix: '',
)
